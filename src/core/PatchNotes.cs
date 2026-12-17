using System;
using System.Collections.Generic;
using System.IO;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;
using Stellar.ToolkitShared;

namespace Stellar.EliteTarget;

/// <summary>
/// "Patch info" window opened from the bottom of the hub: what each release added, newest first, in one scroll area.
/// Text comes from patch_notes_{ko,en,ja}.txt inside the core ("# version | date", then "- line"), so no network is used.
/// For a new release add a block to all three files; the order in the files does not matter.
/// </summary>
internal sealed class PatchNotes
{
	internal sealed class Entry
	{
		public string Version = "";

		public string Date = "";

		public List<string> Lines = new List<string>();
	}

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private readonly Func<string> _lang;

	private IWindowControl? _win;

	public PatchNotes(IPluginServices s, Func<string, string> l, Func<string> lang)
	{
		_s = s;
		L = l;
		_lang = lang;
	}

	internal static List<Entry> Parse(string text)
	{
		List<Entry> list = new List<Entry>();
		foreach (string raw in text.Replace("\r", "").Split('\n'))
		{
			string line = raw.Trim();
			if (line.StartsWith("# "))
			{
				string[] p = line.Substring(2).Split('|');
				list.Add(new Entry { Version = p[0].Trim(), Date = (p.Length > 1) ? p[1].Trim() : "" });
			}
			else if (line.StartsWith("- ") && list.Count > 0)
			{
				list[list.Count - 1].Lines.Add(line.Substring(2).Trim());
			}
		}
		list.Sort((Entry a, Entry b) => CoreSig.Compare(b.Version, a.Version));
		return list;
	}

	internal static List<Entry> Load(string lang)
	{
		string name = (lang == "en" || lang == "ja") ? lang : "ko";
		using Stream? stream = typeof(PatchNotes).Assembly.GetManifestResourceStream("patch_notes_" + name + ".txt");
		if (stream == null)
		{
			return new List<Entry>();
		}
		using StreamReader reader = new StreamReader(stream);
		return Parse(reader.ReadToEnd());
	}

	// Built again after a language change, the texts are fixed when the window is made
	public void Build()
	{
		bool shown = false;
		try
		{
			shown = _win?.IsShown ?? false;
		}
		catch
		{
		}
		Remove();
		Func<ColorRgba?> muted = () => _s.Theme.Colors.MenuMuted;
		Func<ColorRgba?> normal = () => _s.Theme.Colors.MenuText;
		List<HudElement> rows = new List<HudElement>();
		foreach (Entry e in Load(_lang()))
		{
			if (rows.Count > 0)
			{
				rows.Add(new SeparatorElement());
			}
			string version = "v" + e.Version;
			string date = e.Date;
			rows.Add(new RowElement(new HudElement[2]
			{
				new TextElement(() => version, normal, Emphasis: true, 90f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
				new TextElement(() => date, muted, Emphasis: false, 120f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true)
			}, 8f, RowJustify.Left));
			foreach (string t in e.Lines)
			{
				string line = "· " + t;
				rows.Add(new TextElement(() => line, normal, Emphasis: false, 420f));
			}
		}
		HudElement root = new ColumnElement(new HudElement[1]
		{
			new ScrollElement(new ColumnElement(rows.ToArray(), 6f), 420f)
		}, 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.patch", L("패치 정보"), new WindowRect(MathF.Max(20f, MathF.Min(2100f, (float)_s.Framework.ScreenWidth - 460f) - 500f), 60f, 480f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_win?.SetVisible(visible: false);
		}));
		if (shown)
		{
			Open();
		}
	}

	public void Open()
	{
		try
		{
			_win?.SetVisible(visible: true);
			_win?.BringToFront();
		}
		catch
		{
		}
	}

	public void Remove()
	{
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
		_win = null;
	}
}
