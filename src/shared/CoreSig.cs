using System;
using System.Security.Cryptography;
using System.Text;

namespace Stellar.ToolkitShared
{
    /// <summary>
    /// 코어(core.bin) 서명 확인. core.sig 형식 (4줄):
    ///   BPSR-TOOLKIT-CORE
    ///   버전 (예: 3.3.0)
    ///   core.bin 의 SHA-256 (16진수)
    ///   위 3줄("\n" 로 이은 것)에 대한 ECDSA P-256 / SHA-256 서명 (r||s 64바이트, base64)
    /// 비밀 열쇠는 개발자 PC 에만 있고, 여기에는 공개 열쇠만 들어 있다.
    /// </summary>
    internal static class CoreSig
    {
        private const string Magic = "BPSR-TOOLKIT-CORE";
        private static readonly byte[] PubX = Hex("053c624cdc6f23395073581be4ee20a71308bfc72eb9a6463b96311354853db0");
        private static readonly byte[] PubY = Hex("9da1030396d873af7c22dffeef55145633262a11c656f40d39b7e14a23262bf8");

        /// <summary>서명이 맞으면 버전, 아니면 null.</summary>
        public static string? Verify(byte[] bin, string sig)
        {
            try
            {
                var lines = sig.Replace("\r", "").Split('\n');
                if (lines.Length < 4 || lines[0] != Magic) return null;
                string ver = lines[1].Trim(), hash = lines[2].Trim().ToLowerInvariant();
                using (var sha = SHA256.Create())
                    if (ToHex(sha.ComputeHash(bin)) != hash) return null;
                byte[] msg = Encoding.UTF8.GetBytes(Magic + "\n" + ver + "\n" + hash);
                byte[] s = Convert.FromBase64String(lines[3].Trim());
                using var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = PubX, Y = PubY } });
                return ec.VerifyData(msg, s, HashAlgorithmName.SHA256) ? ver : null;
            }
            catch { return null; }
        }

        /// <summary>"3.10.0" > "3.9.2" 같은 버전 비교.</summary>
        public static int Compare(string a, string b)
        {
            var x = a.TrimStart('v').Split('.'); var y = b.TrimStart('v').Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length && int.TryParse(x[i], out var u) ? u : 0, q = i < y.Length && int.TryParse(y[i], out var w) ? w : 0;
                if (p != q) return p.CompareTo(q);
            }
            return 0;
        }

        private static byte[] Hex(string h) { var b = new byte[h.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16); return b; }
        private static string ToHex(byte[] b) { var sb = new StringBuilder(b.Length * 2); foreach (var x in b) sb.Append(x.ToString("x2")); return sb.ToString(); }
    }
}
