using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// Recorded market stock: sample times plus, per item, only the points where the count changed
internal sealed class StockStore
{
	private readonly List<long> _times = new List<long>();

	private readonly Dictionary<int, List<(long T, int N)>> _points = new Dictionary<int, List<(long, int)>>();

	public int Count => _times.Count;

	public long First => (_times.Count > 0) ? _times[0] : 0L;

	public long Last => (_times.Count > 0) ? _times[_times.Count - 1] : 0L;

	public void Add(long time, IEnumerable<KeyValuePair<int, int>> values)
	{
		if (time <= Last)
		{
			return;
		}
		_times.Add(time);
		foreach (KeyValuePair<int, int> v in values)
		{
			if (!_points.TryGetValue(v.Key, out var list))
			{
				_points[v.Key] = list = new List<(long, int)>();
			}
			if (list.Count == 0 || list[list.Count - 1].N != v.Value)
			{
				list.Add((time, v.Value));
			}
		}
	}

	// Count at a moment: the last known value before it, null when the item had not been seen yet
	public int? At(int id, long time)
	{
		if (!_points.TryGetValue(id, out var list) || list[0].T > time)
		{
			return null;
		}
		int lo = 0;
		int hi = list.Count - 1;
		while (lo < hi)
		{
			int mid = (lo + hi + 1) / 2;
			if (list[mid].T <= time)
			{
				lo = mid;
			}
			else
			{
				hi = mid - 1;
			}
		}
		return list[lo].N;
	}

	// The sample closest to a day before the last one; 0 when there is less than an hour to compare
	public long Reference()
	{
		if (_times.Count < 2)
		{
			return 0L;
		}
		long want = Last - 86400;
		int i = _times.BinarySearch(want);
		if (i < 0)
		{
			i = ~i;
			if (i > 0 && want - _times[i - 1] <= _times[i] - want)
			{
				i--;
			}
		}
		// After a long break the newest samples are closer: step back to the one before the break
		while (i > 0 && Last - _times[i] < 3600)
		{
			i--;
		}
		return (Last - _times[i] >= 3600) ? _times[i] : 0L;
	}

	// Market stock of one item now against the reference sample: 10% or more up or down counts as a change
	public string Trend(int id, long reference, string soldOut)
	{
		int? now = At(id, Last);
		if (now == null)
		{
			return "-";
		}
		if (now == 0)
		{
			return soldOut;
		}
		int? old = (reference > 0) ? At(id, reference) : null;
		if (old == null)
		{
			return "-";
		}
		if (old == 0)
		{
			return "▲";
		}
		double pct = (now.Value - old.Value) * 100.0 / old.Value;
		if (Math.Abs(pct) < 10.0)
		{
			return "─";
		}
		return ((pct > 0) ? "▲" : "▼") + Math.Min(999, (int)Math.Round(Math.Abs(pct))).ToString(CultureInfo.InvariantCulture) + "%";
	}

	// Equally spaced values for the chart; hours without a record keep the last known value
	public float[] Values(int id, long start, int bucket, int count)
	{
		float[] r = new float[count];
		int first = _points.TryGetValue(id, out var list) ? list[0].N : 0;
		for (int i = 0; i < count; i++)
		{
			r[i] = At(id, start + (long)i * bucket) ?? first;
		}
		return r;
	}

	// One line per sample: unix time, then id=count for items that changed (a day's file starts with all of them)
	public string Line(long time, IEnumerable<KeyValuePair<int, int>> values, bool full)
	{
		return time.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", values.Where((KeyValuePair<int, int> v) => full || At(v.Key, Last) != v.Value).Select((KeyValuePair<int, int> v) => v.Key.ToString(CultureInfo.InvariantCulture) + "=" + v.Value.ToString(CultureInfo.InvariantCulture)));
	}

	public void Load(string text)
	{
		foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] a = line.Trim().Split('|');
			if (a.Length == 2 && long.TryParse(a[0], out var t))
			{
				Add(t, Parse(a[1], ','));
			}
		}
	}

	public static Dictionary<int, int> Parse(string text, char separator)
	{
		Dictionary<int, int> r = new Dictionary<int, int>();
		foreach (string item in text.Split(separator, StringSplitOptions.RemoveEmptyEntries))
		{
			int k = item.IndexOf('=');
			if (k > 0 && int.TryParse(item.Substring(0, k), out var id) && double.TryParse(item.Substring(k + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
			{
				r[id] = (int)n;
			}
		}
		return r;
	}
}

// Life skill market stock recorder (off by default) and its chart window
internal sealed class StockLog : IDisposable
{
	private const string Prefix = "life_stock_";

	private const int Interval = 600;

	private const int KeepDays = 31;

	// Market category 2, subcategories 201-209 = the nine life professions (one request each)
	private const string ReadLua = @"
pcall(function()
  local SEQ = '__SEQ__'
  rawset(_G, '__lf_log', '')
  local td, tvm = Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')
  local function num(x) return tonumber(tostring(x)) or 0 end
  local subs = rawget(_G, '__lf_log_ids')
  if not subs then
    subs = {}
    local SD = Z.TableMgr.GetTable('StallDetailTableMgr')
    for k in pairs(SD.GetDatas()) do
      local r = SD.GetRow(k, true)
      if r and num(r.Category) == 2 then
        local b = num(r.Subcategory)
        if b >= 201 and b <= 209 then subs[b] = subs[b] or {} table.insert(subs[b], num(r.ItemID)) end
      end
    end
    rawset(_G, '__lf_log_ids', subs)
  end
  local cs = Z.CancelSource.Rent()
  Z.CoroUtil.create_coro_xpcall(function()
    local out = { SEQ }
    pcall(function()
      for b = 201, 209 do
        if subs[b] then
          local ok, r = pcall(function() return tvm:AsyncExchangeList(2, b, cs:CreateToken()) end)
          if ok and r == true then
            for _, id in ipairs(subs[b]) do
              local x = td.ExchangeItemDict[id]
              if x then out[#out+1] = id .. '=' .. num(x.num) end
            end
          end
          Z.Delay(0.3, cs:CreateToken())
        end
      end
    end)
    rawset(_G, '__lf_log', table.concat(out, '|'))
  end)()
end)";

	private static readonly ColorRgba[] Colors = new ColorRgba[7]
	{
		new ColorRgba(0.36f, 0.72f, 1f, 1f), new ColorRgba(1f, 0.66f, 0.25f, 1f), new ColorRgba(0.45f, 0.86f, 0.45f, 1f), new ColorRgba(1f, 0.45f, 0.5f, 1f),
		new ColorRgba(0.75f, 0.6f, 1f, 1f), new ColorRgba(0.95f, 0.9f, 0.4f, 1f), new ColorRgba(0.45f, 0.88f, 0.88f, 1f)
	};

	private static readonly (string Name, int Seconds, int Bucket)[] Spans = new (string, int, int)[3]
	{
		("1일", 86400, 600), ("7일", 604800, 1800), ("30일", 2592000, 7200)
	};

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private readonly IConfigSection? _cfg;

	private StockStore _store = new StockStore();

	private Task<(StockStore Store, string Today, string Day)>? _loading;

	private bool _loaded;

	private string _today = "";

	private string _day = "";

	private int _seq;

	private long _wait;

	private long _nextTry;

	private long _nextPoll;

	private long _ref;

	private IWindowControl? _win;

	private string _name = "";

	private int[] _ids = Array.Empty<int>();

	private int _span;

	private long _start;

	private int _bucket = 600;

	private (float Min, float Max) _range = (0f, 600f);

	private List<ChartSeries> _series = new List<ChartSeries>();

	private string _summary = "";

	private bool _open;

	public bool Enabled { get; private set; }

	public StockLog(IPluginServices s, Func<string, string> l, IConfigSection? cfg)
	{
		_s = s;
		L = l;
		_cfg = cfg;
	}

	public void Init()
	{
		try
		{
			Enabled = (_cfg?.Get("stock_log", 0f) ?? 0f) > 0f;
		}
		catch
		{
		}
		_loading = Task.Run(LoadFiles);
		BuildWindow();
	}

	public void SetEnabled(bool on)
	{
		Enabled = on;
		_nextTry = 0L;
		try
		{
			_cfg?.Set("stock_log", on ? 1f : 0f);
			_cfg?.Save();
		}
		catch
		{
		}
	}

	private static string DayOf(long unix)
	{
		return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
	}

	private (StockStore, string, string) LoadFiles()
	{
		StockStore store = new StockStore();
		string day = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
		string oldest = DateTime.Now.AddDays(-KeepDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
		string today = "";
		foreach (string file in _s.Data.List(Prefix).OrderBy((string x) => x, StringComparer.Ordinal))
		{
			string d = file.Substring(Prefix.Length).Replace(".txt", "");
			if (d.Length != 8)
			{
				continue;
			}
			if (string.CompareOrdinal(d, oldest) < 0)
			{
				_s.Data.Delete(file);
				continue;
			}
			string text = Encoding.UTF8.GetString(_s.Data.Read(file) ?? Array.Empty<byte>());
			store.Load(text);
			if (d == day)
			{
				today = text;
			}
		}
		return (store, today, day);
	}

	// Called only in the world and not while a map is loading, so a map change cannot cut a request short
	public void Tick()
	{
		if (!_loaded)
		{
			if (_loading == null || !_loading.IsCompleted)
			{
				return;
			}
			if (_loading.Status == TaskStatus.RanToCompletion)
			{
				(_store, _today, _day) = _loading.Result;
			}
			else
			{
				// Reading the old records failed: do not write over them
				_s.Log.Warning("[Toolkit] 매물 기록 읽기 실패: " + _loading.Exception?.GetBaseException().Message);
				_loading = null;
				Enabled = false;
				return;
			}
			_loading = null;
			_loaded = true;
			_ref = _store.Reference();
		}
		long now = Environment.TickCount64;
		if (_wait != 0L)
		{
			if (now >= _nextPoll)
			{
				_nextPoll = now + 500;
				Poll(now);
			}
			return;
		}
		if (!Enabled || now < _nextTry || !_s.Lua.Ready)
		{
			return;
		}
		_nextTry = now + 5000;
		long age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _store.Last;
		if (age < Interval)
		{
			return;
		}
		_seq++;
		_wait = now + 30000;
		_s.Lua.DoString(ReadLua.Replace("__SEQ__", _seq.ToString(CultureInfo.InvariantCulture)));
	}

	private void Poll(long now)
	{
		string text = _s.Lua.ReadGlobalString("__lf_log") ?? "";
		int cut = text.IndexOf('|');
		bool mine = ((cut < 0) ? text : text.Substring(0, cut)) == _seq.ToString(CultureInfo.InvariantCulture);
		if (!mine && now < _wait)
		{
			return;
		}
		_wait = 0L;
		Dictionary<int, int> values = (mine && cut > 0) ? StockStore.Parse(text.Substring(cut + 1), '|') : new Dictionary<int, int>();
		if (values.Count == 0)
		{
			_nextTry = now + 60000;
			return;
		}
		Save(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), values);
	}

	private void Save(long time, Dictionary<int, int> values)
	{
		string day = DayOf(time);
		if (day != _day)
		{
			_day = day;
			_today = "";
		}
		_today += _store.Line(time, values, _today.Length == 0) + "\n";
		_store.Add(time, values);
		_ref = _store.Reference();
		_s.Data.Write(Prefix + day + ".txt", Encoding.UTF8.GetBytes(_today));
		if (_open)
		{
			Rebuild();
		}
	}

	private string Fmt(string ko, params object[] a)
	{
		try
		{
			return string.Format(CultureInfo.InvariantCulture, L(ko), a);
		}
		catch
		{
			return ko;
		}
	}

	private static string Clock(long unix, string format)
	{
		return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString(format, CultureInfo.InvariantCulture);
	}

	public string Status()
	{
		if (_store.Count == 0)
		{
			return Enabled ? L("매물 기록 중 · 아직 기록 없음") : "";
		}
		return Fmt("매물 기록 {0}번 · 마지막 {1}", _store.Count, Clock(_store.Last, "MM-dd HH:mm"));
	}

	// What the trend column compares with
	public string Basis()
	{
		if (_store.Count == 0)
		{
			return L("추세: 생활 수익 창에서 매물 기록을 켜면 보여요");
		}
		if (_ref == 0L)
		{
			return L("추세: 기록이 1시간 넘게 쌓이면 보여요");
		}
		return Fmt("추세: {0} 매물을 {1}과 비교 · 10% 안쪽은 ─ · 물품을 누르면 매물량 추세", Clock(_store.Last, "MM-dd HH:mm"), Clock(_ref, "MM-dd HH:mm"));
	}

	public string TrendText(int[] ids)
	{
		if (_store.Count == 0 || ids.Length == 0)
		{
			return "";
		}
		return string.Join((ids.Length > 4) ? "/" : " / ", ids.Select((int id) => _store.Trend(id, _ref, L("품절"))));
	}

	public void Show(string name, int[] ids)
	{
		_name = name;
		_ids = ids;
		_open = true;
		Rebuild();
		_win?.SetVisible(visible: true);
		_win?.BringToFront();
	}

	private static string N0(double v)
	{
		return v.ToString("#,0", CultureInfo.InvariantCulture);
	}

	private void Rebuild()
	{
		// New list object every time: the chart redraws when the reference changes
		List<ChartSeries> list = new List<ChartSeries>();
		List<string> lines = new List<string>();
		if (_store.Count >= 2)
		{
			(string _, int seconds, int bucket) = Spans[_span];
			_bucket = bucket;
			_start = Math.Max(_store.First, _store.Last - seconds);
			int count = Math.Max(2, (int)((_store.Last - _start + bucket - 1) / bucket) + 1);
			for (int i = 0; i < _ids.Length; i++)
			{
				if (_store.At(_ids[i], _store.Last) == null)
				{
					continue;
				}
				string label = (_ids.Length > 1) ? ("Lv." + _ids[i] % 10) : L("매물");
				float[] v = _store.Values(_ids[i], _start, bucket, count);
				list.Add(new ChartSeries(label, Colors[i % Colors.Length], v, Emphasis: true));
				lines.Add(Fmt("{0}: 지금 {1} · 최고 {2} · 최저 {3}", label, N0(v[count - 1]), N0(v.Max()), N0(v.Min())));
			}
			_range = (0f, (float)((count - 1) * bucket));
		}
		_series = list;
		_summary = string.Join("\n", lines);
	}

	// Round the top of the chart up in small steps so the line fills the height
	internal static float? Top(float peak)
	{
		if (peak <= 0f)
		{
			return null;
		}
		double unit = Math.Pow(10.0, Math.Floor(Math.Log10(peak)));
		foreach (double k in new double[10] { 1.0, 1.2, 1.6, 2.0, 2.4, 3.2, 4.0, 6.0, 8.0, 10.0 })
		{
			if (peak <= unit * k)
			{
				return (float)(unit * k);
			}
		}
		return (float)(unit * 10.0);
	}

	private float? VisibleTop()
	{
		int a = Math.Max(0, (int)(_range.Min / _bucket));
		float peak = 0f;
		foreach (ChartSeries s in _series)
		{
			for (int i = a; i < s.Values.Count && i <= (int)Math.Ceiling(_range.Max / _bucket); i++)
			{
				peak = Math.Max(peak, s.Values[i]);
			}
		}
		return Top(peak);
	}

	private void BuildWindow()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] spans = new HudElement[Spans.Length];
		for (int num = 0; num < Spans.Length; num++)
		{
			int i = num;
			spans[num] = new ButtonElement(() => L(Spans[i].Name), delegate
			{
				_span = i;
				Rebuild();
			}, null, null, () => _span == i, 80f);
		}
		HudElement chart = new LineChartElement(() => _series, () => _bucket, (float v) => (v >= 100000f) ? (N0(v / 1000f) + "k") : N0(v),
			(float v) => Clock(_start + (long)v, (_range.Max - _range.Min > 172800f) ? "MM-dd" : "HH:mm"),
			() => L("매물"), () => "", () => _range, delegate((float Min, float Max) r)
			{
				_range = r;
			}, 680f, 280f, 4, 6, VisibleTop);
		HudElement root = new ColumnElement(new HudElement[5]
		{
			new TextElement(() => _name, null, Emphasis: true, 680f),
			new RowElement(spans, 6f, RowJustify.Left),
			new ConditionalElement(() => _series.Count > 0, chart, new TextElement(() => L("아직 그릴 기록이 없어요. 매물 기록을 켜 두면 10분마다 쌓여요"), color, Emphasis: false, 680f)),
			new TextElement(() => _summary, null, Emphasis: false, 680f),
			new TextElement(() => L("게임이 꺼져 있던 시간은 마지막 값으로 이어서 그려요"), color, Emphasis: false, 680f, TextAlign.Left, Shadow: false, 11)
		}, 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.life.graph", L("매물량 추세"), new WindowRect(300f, 180f, 710f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_open = false;
			_win?.SetVisible(visible: false);
		}));
	}

	public void Dispose()
	{
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
	}
}
