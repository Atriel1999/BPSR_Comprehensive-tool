using System;
using System.IO;
using System.Reflection;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;
using Stellar.ToolkitShared;

namespace Stellar.ToolkitLoader
{
    /// <summary>
    /// 종합툴 로더. 이 DLL 은 거의 바뀌지 않고, 실제 기능(코어)을 서명 확인 후 메모리로 불러 실행한다.
    ///  - 이 폴더의 core.bin + core.sig (업데이트로 받은 것) 서명이 맞고 내장 코어보다 새 버전이면 그것을,
    ///  - 아니면 이 DLL 안에 들어 있는 내장 코어를 쓴다.
    /// 코어는 .dll 이 아니라서 프레임워크가 따로 플러그인으로 읽지 않는다.
    /// </summary>
    public sealed class Loader : IStellarPlugin, IDisposable
    {
        public string Name => "종합툴";
        private readonly object? _inner;

        public Loader(IPluginServices s)
        {
            try
            {
                string? dir = FindDir();
                byte[]? bin = null; string ver = "", src = "";
                // 내장 코어
                byte[]? eb = Res("core.bin"); string? es = ResText("core.sig");
                string? ev = eb != null && es != null ? CoreSig.Verify(eb, es) : null;
                if (ev != null) { bin = eb; ver = ev; src = "built-in"; }
                // 업데이트로 받은 코어
                if (dir != null)
                {
                    string fb = Path.Combine(dir, "core.bin"), fs = Path.Combine(dir, "core.sig");
                    if (File.Exists(fb) && File.Exists(fs))
                    {
                        byte[] b = File.ReadAllBytes(fb);
                        string? fv = CoreSig.Verify(b, File.ReadAllText(fs));
                        if (fv == null) s.Log.Warning("[종합툴] 받은 코어의 서명이 맞지 않아 내장 코어를 씁니다");
                        else if (bin == null || CoreSig.Compare(fv, ver) > 0) { bin = b; ver = fv; src = "update"; }
                    }
                }
                if (bin == null) { s.Log.Warning("[종합툴] 서명이 맞는 코어가 없어 실행하지 않습니다"); return; }
                AppDomain.CurrentDomain.SetData("stellar.toolkit.dir", dir ?? "");
                AppDomain.CurrentDomain.SetData("stellar.toolkit.core", ver + " (" + src + ")");
                var asm = Assembly.Load(bin);
                var t = asm.GetType("Stellar.EliteTarget.Plugin", true)!;
                _inner = Activator.CreateInstance(t, s);
                s.Log.Info("[종합툴] 코어 " + ver + " (" + src + ") 실행");
            }
            catch (Exception ex) { try { s.Log.Warning("[종합툴] 코어 실행 실패: " + (ex.InnerException ?? ex).Message); } catch { } }
        }

        public void Dispose() { try { (_inner as IDisposable)?.Dispose(); } catch { } }

        private static string? FindDir()
        {
            try
            {
                string loc = typeof(Loader).Assembly.Location;
                if (!string.IsNullOrEmpty(loc)) return Path.GetDirectoryName(loc);
            }
            catch { }
            foreach (var root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                try
                {
                    string d = Path.Combine(root ?? "", "stellar", "plugins", "toolkit");
                    if (Directory.Exists(d)) return d;
                }
                catch { }
            }
            return null;
        }

        private static byte[]? Res(string name)
        {
            using var st = typeof(Loader).Assembly.GetManifestResourceStream(name);
            if (st == null) return null;
            using var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray();
        }
        private static string? ResText(string name) { var b = Res(name); return b == null ? null : System.Text.Encoding.UTF8.GetString(b); }
    }
}
