using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Stellar.EliteTarget;

// Book window only: books this character already read come from the game codex
// (handbook_vm.IsUnlock(2 = reading, bookId)), matched to collection rows by name,
// and are written into the per-map done files once per character, so nobody walks to a book already read.
internal sealed partial class Chest
{
	private const string BookLua = @"
rawset(_G, '__tk_bk_read', function(s)
  local ok, e = pcall(function()
    local vm = Z.VMMgr.GetVM('handbook')
    local read = {}
    for _, r in pairs(Z.TableMgr.GetTable('NoteReadingBookTableMgr').GetDatas()) do
      local u = false
      pcall(function() u = vm.IsUnlock(2, r.Id) and true or false end)
      if u then read[tostring(r.BookName)] = true end
    end
    local CT = Z.TableMgr.GetTable('CollectionTableMgr')
    local o = {}
    for id in string.gmatch(s, '%d+') do
      local n = ''
      pcall(function() n = tostring(CT.GetRow(tonumber(id)).CollectionName) end)
      if read[n] then o[#o + 1] = id end
    end
    rawset(_G, '__tk_ch_out', table.concat(o, ','))
  end)
  if not ok then rawset(_G, '__tk_ch_out', 'err ' .. tostring(e)) end
end)";

	private string _bookSynced = "";

	private void BookSync()
	{
		if (!_book || _charId == "0" || _bookSynced == _charId || !_s.Lua.Ready)
		{
			return;
		}
		_bookSynced = _charId;
		try
		{
			_s.Lua.DoString("if rawget(_G,'__tk_bk_read') == nil then " + BookLua + " end");
			HashSet<int> cfgs = new HashSet<int>();
			foreach (MapInfo m in _maps)
			{
				cfgs.UnionWith(m.Cfg.Values);
			}
			string r = Call("__tk_bk_read('" + string.Join(",", cfgs) + "')");
			if (r.StartsWith("err"))
			{
				Event(L("도감에서 읽은 책을 못 읽었어요: ") + r.Substring(3).Trim());
				return;
			}
			HashSet<int> read = new HashSet<int>();
			foreach (string p in r.Split(',', StringSplitOptions.RemoveEmptyEntries))
			{
				if (int.TryParse(p, out var c))
				{
					read.Add(c);
				}
			}
			int added = 0;
			foreach (MapInfo m in _maps)
			{
				string file = Pfx + "_done_" + _charId + "_" + m.Id + ".txt";
				HashSet<long> done = ReadIds(file);
				int before = done.Count;
				foreach (KeyValuePair<long, int> kv in m.Cfg)
				{
					if (read.Contains(kv.Value))
					{
						done.Add(kv.Key);
					}
				}
				if (done.Count != before)
				{
					added += done.Count - before;
					StringBuilder sb = new StringBuilder();
					foreach (long u in done)
					{
						sb.Append(u).Append('\n');
					}
					_s.Data.Write(file, Encoding.UTF8.GetBytes(sb.ToString()));
				}
			}
			_cntAt = 0L;
			Event(F("도감 확인: 캐릭터 {0} 이(가) 읽은 책 {1}종 · 새로 기록한 책 {2}권", _charId, read.Count, added));
		}
		catch (Exception ex)
		{
			Event(L("도감 확인 오류: ") + ex.Message);
		}
	}
}
