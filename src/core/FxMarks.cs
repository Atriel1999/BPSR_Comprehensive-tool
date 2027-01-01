using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Panda.ZEffect;
using UnityEngine;

namespace Stellar.EliteTarget;

/// <summary>
/// The effects that exist right now (ZEffectManager.EffectDict, no search through the scene) whose object name contains one of the words,
/// as "uid|name|belong|from|model|offsetX|x|y|z" joined with ';'. Same reader as MemProbe "fx" (0.03 to 0.17 ms a read in the game). Read only.
/// </summary>
internal static class FxMarks
{
	// effect uid -> name when it matches, "" when it does not. Not stored until the object is loaded.
	private static readonly Dictionary<long, string> _names = new Dictionary<long, string>();

	private static readonly HashSet<long> _live = new HashSet<long>();

	public static void Clear()
	{
		_names.Clear();
		_live.Clear();
	}

	public static string Read(string[] words)
	{
		var dict = ZEffectManager.Instance?.EffectDict;
		if (dict == null)
		{
			return "";
		}
		StringBuilder sb = new StringBuilder();
		_live.Clear();
		var e = dict.GetEnumerator();
		while (e.MoveNext())
		{
			var kv = e.Current;
			long uid = kv.Key;
			_live.Add(uid);
			bool known = _names.TryGetValue(uid, out string? name);
			if (known && name!.Length == 0)
			{
				continue;
			}
			ZEffect fx = kv.Value;
			if (fx == null)
			{
				continue;
			}
			GameObject go = fx.GetGo();
			if (go == null)
			{
				continue;
			}
			if (!known)
			{
				string full = go.name ?? "";
				name = "";
				foreach (string w in words)
				{
					if (full.Contains(w))
					{
						name = full.Replace("(Clone)", "").Trim().Replace('|', ' ').Replace(';', ' ');
						break;
					}
				}
				_names[uid] = name;
				if (name.Length == 0)
				{
					continue;
				}
			}
			var c = fx.Context;
			if (c == null)
			{
				continue;
			}
			Vector3 p = go.transform.position;
			if (sb.Length > 0)
			{
				sb.Append(';');
			}
			sb.Append(uid).Append('|').Append(name).Append('|').Append(c.BelongUuid).Append('|').Append(c.FromUuid).Append('|').Append(c.BelongModelUuid)
				.Append('|').Append(F(c.Offset.x)).Append('|').Append(F(p.x)).Append('|').Append(F(p.y)).Append('|').Append(F(p.z));
		}
		if (_names.Count > _live.Count + 500)
		{
			List<long> gone = new List<long>();
			foreach (long k in _names.Keys)
			{
				if (!_live.Contains(k))
				{
					gone.Add(k);
				}
			}
			foreach (long k in gone)
			{
				_names.Remove(k);
			}
		}
		return sb.ToString();
	}

	private static string F(float v)
	{
		return v.ToString("F2", CultureInfo.InvariantCulture);
	}
}
