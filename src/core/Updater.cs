using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;
using Stellar.ToolkitShared;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 업데이트: 게임에 들어오면 GitHub 최신 Release 를 한 번 확인 → 새 버전이면 메뉴에 [업데이트] →
    /// core.bin / core.sig 를 받아 서명 확인 → 로더 폴더에 저장 → 다음 접속 때 로더가 서명을 다시 확인하고 실행.
    /// github.com 쪽 주소에서만 받는다.
    /// </summary>
    public sealed partial class Plugin
    {
        private const string Repo = "Atriel1999/bpsr_comprehensive-tool";
        private static readonly string[] AllowedHosts = { "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

        private string _updText = "", _updVer = "", _updBin = "", _updSig = "", _updNote = "";
        private volatile bool _updBusy, _updReady, _updChecked;

        private static string CoreDir => AppDomain.CurrentDomain.GetData("stellar.toolkit.dir") as string ?? "";
        private static string CoreInfo => AppDomain.CurrentDomain.GetData("stellar.toolkit.core") as string ?? Version;

        private static HttpClient NewClient()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("BPSR-Toolkit/" + Version);
            return h;
        }

        private static bool Allowed(Uri? u) => u != null && u.Scheme == "https" && AllowedHosts.Contains(u.Host.ToLowerInvariant());

        private void CheckUpdate()
        {
            if (_updChecked) return;
            _updChecked = true;
            if (CoreDir.Length == 0) { _updText = "v" + Version; return; }   // 로더 없이 실행 중이면 업데이트 안 함
            _updText = F("v{0} · 업데이트 확인 중…", Version);
            Task.Run(async () =>
            {
                try
                {
                    using var h = NewClient();
                    var res = await h.GetAsync("https://api.github.com/repos/" + Repo + "/releases/latest");
                    if (!res.IsSuccessStatusCode) { _updText = F("v{0} · 업데이트 확인 실패 ({1})", Version, (int)res.StatusCode); return; }
                    string js = await res.Content.ReadAsStringAsync();
                    string tag = (MiniJson.Str(js, "tag_name") ?? "").TrimStart('v');
                    var urls = MiniJson.All(js, "browser_download_url");
                    string bin = urls.FirstOrDefault(u => u.EndsWith("/core.bin")) ?? "", sig = urls.FirstOrDefault(u => u.EndsWith("/core.sig")) ?? "";
                    string body = (MiniJson.Str(js, "body") ?? "").Replace("\r", "");
                    if (tag.Length == 0 || bin.Length == 0 || sig.Length == 0) { _updText = F("v{0} · 최신", Version); return; }
                    if (CoreSig.Compare(tag, Version) <= 0) { _updText = F("v{0} · 최신", Version); return; }
                    _updVer = tag; _updBin = bin; _updSig = sig;
                    _updNote = string.Join(" · ", body.Split('\n').Select(x => x.Trim().TrimStart('-', '*', ' ')).Where(x => x.Length > 0).Take(3));
                    _updText = F("새 버전 v{0} 있음 (지금 v{1})", tag, Version);
                }
                catch (Exception ex) { _updText = F("v{0} · 업데이트 확인 실패", Version); try { _s.Log.Warning("[종합툴] update check: " + ex.Message); } catch { } }
            });
        }

        private void DoUpdate()
        {
            if (_updBusy || _updReady || _updVer.Length == 0) return;
            _updBusy = true;
            _updText = F("v{0} 받는 중…", _updVer);
            string ver = _updVer, binUrl = _updBin, sigUrl = _updSig;
            Task.Run(async () =>
            {
                try
                {
                    using var h = NewClient();
                    async Task<byte[]> Get(string url)
                    {
                        var u = new Uri(url);
                        if (!Allowed(u)) throw new Exception("허용되지 않은 주소 " + u.Host);
                        var r = await h.GetAsync(u);
                        if (!Allowed(r.RequestMessage?.RequestUri)) throw new Exception("허용되지 않은 주소로 이동됨");
                        r.EnsureSuccessStatusCode();
                        return await r.Content.ReadAsByteArrayAsync();
                    }
                    byte[] bin = await Get(binUrl);
                    string sig = System.Text.Encoding.UTF8.GetString(await Get(sigUrl));
                    string? v = CoreSig.Verify(bin, sig);
                    if (v == null) { _updText = L("서명이 맞지 않아 업데이트하지 않았어요"); return; }
                    if (CoreSig.Compare(v, ver) != 0) { _updText = L("버전이 맞지 않아 업데이트하지 않았어요"); return; }
                    string dir = CoreDir;
                    string tb = Path.Combine(dir, "core.bin.tmp"), ts = Path.Combine(dir, "core.sig.tmp");
                    File.WriteAllBytes(tb, bin); File.WriteAllText(ts, sig);
                    File.Copy(tb, Path.Combine(dir, "core.bin"), true); File.Copy(ts, Path.Combine(dir, "core.sig"), true);
                    try { File.Delete(tb); File.Delete(ts); } catch { }
                    _updReady = true;
                    _updText = F("v{0} 받음 · 게임을 다시 켜면 적용돼요", v);
                }
                catch (Exception ex) { _updText = F("업데이트 실패: {0}", ex.Message); }
                finally { _updBusy = false; }
            });
        }

        private HudElement UpdateRow() => new RowElement(new HudElement[]
        {
            new TextElement(() => _updText, () => _updVer.Length > 0 && !_updReady ? StatusOn : MenuMuted(), Emphasis: false, 300f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
            new ConditionalElement(() => _updVer.Length > 0 && !_updReady,
                new ButtonElement(() => _updBusy ? L("받는 중…") : L("업데이트"), DoUpdate, () => !_updBusy, null, null, 90f)),
        }, 8f, RowJustify.Left);

        private HudElement UpdateNoteRow() => new TextElement(() => _updVer.Length > 0 && !_updReady && _updNote.Length > 0 ? _updNote : "",
            () => MenuMuted(), Emphasis: false, 416f, TextAlign.Left, Shadow: false, 11);
    }
}
