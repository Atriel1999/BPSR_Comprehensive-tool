using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Stellar.EliteTarget;

/// <summary>
/// White ring pictures (PNG bytes) for the buff tracker gauge. A ring is drawn once per size and step and cached; the colour comes
/// from the image tint, so one set serves every colour. Step k of <see cref="Steps"/> shows k/Steps of the ring, clockwise from the top.
/// </summary>
internal static class RingArt
{
	public const int Steps = 48;

	private static readonly Dictionary<(int size, int outer, int step), byte[]> Cache = new Dictionary<(int, int, int), byte[]>();

	/// <summary>Ring thickness in px for an icon of this size.</summary>
	public static float Thickness(int size)
	{
		return MathF.Max(2f, size * 0.075f);
	}

	/// <summary>Ring picture: outer = 1 is the outermost ring, outer = 0 the inner one (inside the outer ring's room).</summary>
	public static byte[] Get(int size, bool outer, float fraction)
	{
		int step = Math.Clamp((int)MathF.Round(fraction * Steps), 0, Steps);
		var key = (size, outer ? 1 : 0, step);
		lock (Cache)
		{
			if (Cache.TryGetValue(key, out byte[]? hit))
			{
				return hit;
			}
			byte[] png = Draw(size, outer, step / (float)Steps);
			Cache[key] = png;
			return png;
		}
	}

	/// <summary>Filled white disc of this diameter (cached), tinted to shade an icon.</summary>
	public static byte[] Disc(int size)
	{
		var key = (size, 2, 0);
		lock (Cache)
		{
			if (Cache.TryGetValue(key, out byte[]? hit))
			{
				return hit;
			}
			float c = size / 2f;
			byte[] rgba = new byte[size * size * 4];
			for (int y = 0; y < size; y++)
			{
				for (int x = 0; x < size; x++)
				{
					float dx = x + 0.5f - c;
					float dy = y + 0.5f - c;
					float a = Math.Clamp(c - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0f, 1f);
					int i = (y * size + x) * 4;
					rgba[i] = 255;
					rgba[i + 1] = 255;
					rgba[i + 2] = 255;
					rgba[i + 3] = (byte)(a * 255f);
				}
			}
			byte[] png = Png(size, size, rgba);
			Cache[key] = png;
			return png;
		}
	}

	private static byte[] Draw(int size, bool outer, float fraction)
	{
		float t = Thickness(size);
		float c = size / 2f;
		float rOut = outer ? c - 0.5f : c - 0.5f - t - 1.5f;
		float rIn = rOut - t;
		byte[] rgba = new byte[size * size * 4];
		for (int y = 0; y < size; y++)
		{
			for (int x = 0; x < size; x++)
			{
				float dx = x + 0.5f - c;
				float dy = y + 0.5f - c;
				float d = MathF.Sqrt(dx * dx + dy * dy);
				// anti-aliased band between rIn and rOut
				float a = MathF.Min(Math.Clamp(rOut - d + 0.5f, 0f, 1f), Math.Clamp(d - rIn + 0.5f, 0f, 1f));
				if (a <= 0f)
				{
					continue;
				}
				// angle clockwise from the top, 0..1
				float ang = MathF.Atan2(dx, -dy) / (2f * MathF.PI);
				if (ang < 0f)
				{
					ang += 1f;
				}
				if (fraction < 1f && ang > fraction)
				{
					continue;
				}
				int i = (y * size + x) * 4;
				rgba[i] = 255;
				rgba[i + 1] = 255;
				rgba[i + 2] = 255;
				rgba[i + 3] = (byte)(a * 255f);
			}
		}
		return Png(size, size, rgba);
	}

	private static byte[] Png(int w, int h, byte[] rgba)
	{
		using MemoryStream ms = new MemoryStream();
		ms.Write(new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 });
		byte[] ihdr = new byte[13];
		BE(ihdr, 0, (uint)w);
		BE(ihdr, 4, (uint)h);
		ihdr[8] = 8;
		ihdr[9] = 6;
		Chunk(ms, "IHDR", ihdr);
		byte[] raw = new byte[(w * 4 + 1) * h];
		for (int y = 0; y < h; y++)
		{
			raw[y * (w * 4 + 1)] = 0;
			Buffer.BlockCopy(rgba, y * w * 4, raw, y * (w * 4 + 1) + 1, w * 4);
		}
		using (MemoryStream z = new MemoryStream())
		{
			using (ZLibStream zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
			{
				zs.Write(raw, 0, raw.Length);
			}
			Chunk(ms, "IDAT", z.ToArray());
		}
		Chunk(ms, "IEND", Array.Empty<byte>());
		return ms.ToArray();
	}

	private static void Chunk(Stream s, string type, byte[] data)
	{
		byte[] len = new byte[4];
		BE(len, 0, (uint)data.Length);
		s.Write(len);
		byte[] td = new byte[4 + data.Length];
		for (int i = 0; i < 4; i++)
		{
			td[i] = (byte)type[i];
		}
		Buffer.BlockCopy(data, 0, td, 4, data.Length);
		s.Write(td);
		byte[] crc = new byte[4];
		BE(crc, 0, Crc(td));
		s.Write(crc);
	}

	private static void BE(byte[] b, int o, uint v)
	{
		b[o] = (byte)(v >> 24);
		b[o + 1] = (byte)(v >> 16);
		b[o + 2] = (byte)(v >> 8);
		b[o + 3] = (byte)v;
	}

	private static uint[]? _crcTable;

	private static uint Crc(byte[] data)
	{
		if (_crcTable == null)
		{
			uint[] t = new uint[256];
			for (uint n = 0; n < 256; n++)
			{
				uint c = n;
				for (int k = 0; k < 8; k++)
				{
					c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
				}
				t[n] = c;
			}
			_crcTable = t;
		}
		uint crc = 0xFFFFFFFFu;
		foreach (byte b in data)
		{
			crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
		}
		return crc ^ 0xFFFFFFFFu;
	}
}
