using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace PassionTrace;

// The part of Settings a preset carries. The three feature switches stay per character on purpose:
// changing a preset must never turn automatic input on.
internal sealed class PresetData
{
	public int Ms { get; set; } = 40;

	public int Mask { get; set; } = 62;

	public bool[] GroupOn { get; set; } = Array.Empty<bool>();

	public Rule[] Rules { get; set; } = Array.Empty<Rule>();

	public List<Rule>[] Extra { get; set; } = Array.Empty<List<Rule>>();

	public static PresetData From(Settings s)
	{
		return Clone(new PresetData
		{
			Ms = s.Ms,
			Mask = s.Mask,
			GroupOn = s.GroupOn,
			Rules = s.Rules,
			Extra = s.Extra
		});
	}

	public static PresetData Clone(PresetData d)
	{
		return JsonSerializer.Deserialize<PresetData>(JsonSerializer.Serialize(d))!;
	}

	public void ApplyTo(Settings s)
	{
		PresetData d = Clone(this);
		s.Ms = d.Ms;
		s.Mask = d.Mask;
		s.GroupOn = d.GroupOn;
		s.Rules = d.Rules;
		s.Extra = d.Extra;
	}

	public string Key()
	{
		return JsonSerializer.Serialize(this);
	}

	// Files and share codes come from outside: missing lists make Valid() throw, which also means "not usable".
	public bool Valid()
	{
		try
		{
			Settings s = new Settings();
			ApplyTo(s);
			return s.Valid();
		}
		catch
		{
			return false;
		}
	}
}

internal sealed class Preset
{
	public string Id { get; set; } = "";

	public string Name { get; set; } = "";

	public PresetData Data { get; set; } = new PresetData();
}

internal sealed class PresetFile
{
	public int Version { get; set; } = 1;

	public List<Preset> Items { get; set; } = new List<Preset>();
}

// One list for all characters. Two game clients may run on the same PC, so every change re-reads the file first,
// changes only its own preset and replaces the file in one step.
internal sealed class PresetStore
{
	public const int MaxCount = 50;

	public const int MaxName = 20;

	private const string CodeHead = "BPSRIH1:";

	private const int MaxCode = 65536;

	private const int MaxJson = 1048576;

	private static readonly JsonSerializerOptions Readable = new JsonSerializerOptions
	{
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private readonly string _path;

	public List<Preset> Items { get; private set; } = new List<Preset>();

	public PresetStore(string path)
	{
		_path = path;
	}

	public Preset? Find(string? id)
	{
		return Items.Find((Preset p) => p.Id == id);
	}

	// Throws when the file exists but cannot be used, so a damaged file is never overwritten.
	public void Reload()
	{
		if (!File.Exists(_path))
		{
			Items = new List<Preset>();
			return;
		}
		PresetFile? f = JsonSerializer.Deserialize<PresetFile>(File.ReadAllText(_path));
		if (f?.Items == null || f.Version != 1 || f.Items.Any((Preset p) => p == null || string.IsNullOrEmpty(p.Id) || p.Name == null || p.Data == null || !p.Data.Valid()))
		{
			throw new InvalidDataException("preset file");
		}
		Items = f.Items;
	}

	private T Change<T>(Func<T> act)
	{
		using Mutex mutex = new Mutex(initiallyOwned: false, "BPSR_InputHelper_Presets");
		bool held;
		try
		{
			held = mutex.WaitOne(1000);
		}
		catch (AbandonedMutexException)
		{
			held = true;
		}
		if (!held)
		{
			throw new IOException("preset file busy");
		}
		try
		{
			Reload();
			T result = act();
			Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
			string tmp = _path + "." + Environment.ProcessId + ".tmp";
			File.WriteAllText(tmp, JsonSerializer.Serialize(new PresetFile { Items = Items }, Readable));
			File.Move(tmp, _path, overwrite: true);
			return result;
		}
		finally
		{
			mutex.ReleaseMutex();
		}
	}

	public Preset? Add(string name, PresetData data)
	{
		return Change(delegate
		{
			if (Items.Count >= MaxCount)
			{
				return null;
			}
			Preset p = new Preset
			{
				Id = Guid.NewGuid().ToString("N"),
				Name = Unique(name, null),
				Data = PresetData.Clone(data)
			};
			Items.Add(p);
			return p;
		});
	}

	public bool Update(string id, PresetData data)
	{
		return Change(delegate
		{
			Preset? p = Find(id);
			if (p == null)
			{
				return false;
			}
			p.Data = PresetData.Clone(data);
			return true;
		});
	}

	public bool Rename(string id, string name)
	{
		return Change(delegate
		{
			Preset? p = Find(id);
			if (p == null)
			{
				return false;
			}
			p.Name = Unique(name, id);
			return true;
		});
	}

	public bool Remove(string id)
	{
		return Change(() => Items.Count > 1 && Items.RemoveAll((Preset p) => p.Id == id) > 0);
	}

	// Names are drawn by the game's rich text, so tag brackets and control characters are dropped.
	public static string CleanName(string? name)
	{
		string s = new string((name ?? "").Where((char c) => !char.IsControl(c) && c != '<' && c != '>').ToArray()).Trim();
		return Cut(s, MaxName);
	}

	private static string Cut(string s, int n)
	{
		if (s.Length <= n)
		{
			return s;
		}
		return s.Substring(0, char.IsHighSurrogate(s[n - 1]) ? (n - 1) : n).TrimEnd();
	}

	private string Unique(string name, string? self)
	{
		string text = CleanName(name);
		if (text.Length == 0)
		{
			text = "프리셋";
		}
		string result = text;
		int n = 2;
		while (Items.Exists((Preset p) => p.Id != self && p.Name == result))
		{
			string tail = " " + n++;
			result = Cut(text, MaxName - tail.Length) + tail;
		}
		return result;
	}

	public static string Export(Preset p)
	{
		byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Preset { Name = p.Name, Data = p.Data }, Readable);
		using MemoryStream ms = new MemoryStream();
		using (DeflateStream z = new DeflateStream(ms, CompressionLevel.SmallestSize))
		{
			z.Write(json, 0, json.Length);
		}
		return CodeHead + Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
	}

	// Finds a code anywhere in the pasted text (a chat message may have words around it). Null = no usable code.
	public static Preset? Import(string? text)
	{
		if (string.IsNullOrEmpty(text) || text.Length > MaxCode)
		{
			return null;
		}
		Match m = Regex.Match(text, CodeHead + "([A-Za-z0-9_-]+)");
		if (!m.Success)
		{
			return null;
		}
		try
		{
			string b = m.Groups[1].Value.Replace('-', '+').Replace('_', '/');
			using DeflateStream z = new DeflateStream(new MemoryStream(Convert.FromBase64String(b.PadRight((b.Length + 3) / 4 * 4, '='))), CompressionMode.Decompress);
			using MemoryStream ms = new MemoryStream();
			byte[] buf = new byte[8192];
			int n;
			while ((n = z.Read(buf, 0, buf.Length)) > 0)
			{
				ms.Write(buf, 0, n);
				if (ms.Length > MaxJson)
				{
					return null;
				}
			}
			Preset? p = JsonSerializer.Deserialize<Preset>(ms.ToArray());
			if (p?.Data == null || !p.Data.Valid())
			{
				return null;
			}
			p.Id = "";
			p.Name = CleanName(p.Name);
			return p;
		}
		catch
		{
			return null;
		}
	}
}

// Windows clipboard, text only. Used only when the user presses the share buttons.
internal static class Clip
{
	private const uint UnicodeText = 13;

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool OpenClipboard(IntPtr owner);

	[DllImport("user32.dll")]
	private static extern bool CloseClipboard();

	[DllImport("user32.dll")]
	private static extern bool EmptyClipboard();

	[DllImport("user32.dll")]
	private static extern IntPtr GetClipboardData(uint format);

	[DllImport("user32.dll")]
	private static extern IntPtr SetClipboardData(uint format, IntPtr data);

	[DllImport("kernel32.dll")]
	private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);

	[DllImport("kernel32.dll")]
	private static extern IntPtr GlobalFree(IntPtr mem);

	[DllImport("kernel32.dll")]
	private static extern IntPtr GlobalLock(IntPtr mem);

	[DllImport("kernel32.dll")]
	private static extern bool GlobalUnlock(IntPtr mem);

	[DllImport("kernel32.dll")]
	private static extern UIntPtr GlobalSize(IntPtr mem);

	private static bool Open()
	{
		for (int i = 0; i < 5; i++)
		{
			if (OpenClipboard(IntPtr.Zero))
			{
				return true;
			}
			Thread.Sleep(5);
		}
		return false;
	}

	public static bool Set(string text)
	{
		byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
		IntPtr mem = GlobalAlloc(2u, (UIntPtr)(uint)bytes.Length);
		if (mem == IntPtr.Zero)
		{
			return false;
		}
		IntPtr p = GlobalLock(mem);
		if (p == IntPtr.Zero)
		{
			GlobalFree(mem);
			return false;
		}
		Marshal.Copy(bytes, 0, p, bytes.Length);
		GlobalUnlock(mem);
		if (!Open())
		{
			GlobalFree(mem);
			return false;
		}
		try
		{
			EmptyClipboard();
			if (SetClipboardData(UnicodeText, mem) != IntPtr.Zero)
			{
				return true; // Windows owns the memory now
			}
			GlobalFree(mem);
			return false;
		}
		finally
		{
			CloseClipboard();
		}
	}

	public static string? Get()
	{
		if (!Open())
		{
			return null;
		}
		try
		{
			IntPtr mem = GetClipboardData(UnicodeText);
			IntPtr p = (mem == IntPtr.Zero) ? IntPtr.Zero : GlobalLock(mem);
			if (p == IntPtr.Zero)
			{
				return null;
			}
			try
			{
				int chars = (int)Math.Min((ulong)GlobalSize(mem) / 2, 1048576uL);
				string s = Marshal.PtrToStringUni(p, chars);
				int end = s.IndexOf('\0');
				return (end < 0) ? s : s.Substring(0, end);
			}
			finally
			{
				GlobalUnlock(mem);
			}
		}
		finally
		{
			CloseClipboard();
		}
	}
}
