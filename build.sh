#!/usr/bin/env bash
# 종합툴 빌드: 코어(out/core.bin) → 서명(out/core.sig) → 로더(out/Stellar.Toolkit.dll, 코어 내장)
# 필요한 참조 DLL 위치 (게임/프레임워크 파일이라 저장소에는 넣지 않음):
#   DOTNET_REFS  : .NET 6 참조 어셈블리 폴더 (System.Runtime.dll 등)
#   STELLAR_ABS  : Stellar.Abstractions.dll
#   BEPINEX      : 게임의 BepInEx 폴더 (core/Il2CppInterop.Runtime.dll, interop/UnityEngine.CoreModule.dll, interop/Il2Cppmscorlib.dll)
#   HARMONY      : 0Harmony.dll (기본값: $BEPINEX/core/0Harmony.dll)
#   CSC          : csc.dll 경로 (예: /usr/lib/dotnet/sdk/8.0.x/Roslyn/bincore/csc.dll)
#   SIGN_KEY     : 서명 비밀 열쇠 (.pem). 저장소 밖에 둘 것
set -euo pipefail
cd "$(dirname "$0")"
HARMONY="${HARMONY:-${BEPINEX:-}/core/0Harmony.dll}"
: "${DOTNET_REFS:?}" "${STELLAR_ABS:?}" "${BEPINEX:?}" "${CSC:?}" "${SIGN_KEY:?SIGN_KEY 를 지정하세요}"
VER=$(grep -oP 'const string Version = "\K[^"]+' src/core/Plugin.cs)
mkdir -p out
REFS=""; for f in "$DOTNET_REFS"/*.dll; do REFS="$REFS -r:$f"; done
OPTS="-nologo -noconfig -nostdlib+ -target:library -optimize+ -nullable:enable -langversion:latest -deterministic -nowarn:CS8600,CS8603,CS8604,CS8618,CS8625,CS8602,CS8601,CS8632,CS0414"
# 1) 코어
RES=""; for f in src/core/*.png src/core/Lang.*.json src/core/*.txt; do RES="$RES -resource:$f,$(basename "$f")"; done
dotnet "$CSC" $OPTS -out:out/core.bin $RES $REFS \
  -r:"$STELLAR_ABS" -r:"$HARMONY" -r:"$BEPINEX/interop/UnityEngine.CoreModule.dll" \
  -r:"$BEPINEX/interop/Il2Cppmscorlib.dll" -r:"$BEPINEX/core/Il2CppInterop.Runtime.dll" \
  -r:"$BEPINEX/interop/Panda.Script.dll" -r:"$BEPINEX/interop/Panda.ZRpcGen.dll" -r:"$BEPINEX/interop/ZUtil.dll" \
  -r:"$BEPINEX/interop/UnityEngine.InputLegacyModule.dll" \
  src/core/*.cs src/shared/*.cs
# 2) 서명
python3 sign.py "$SIGN_KEY" out/core.bin "$VER"
# 3) 로더 (코어·서명 내장)
dotnet "$CSC" $OPTS -out:out/Stellar.Toolkit.dll -resource:out/core.bin,core.bin -resource:out/core.sig,core.sig \
  $REFS -r:"$STELLAR_ABS" src/loader/*.cs src/shared/*.cs
echo "built v$VER: out/Stellar.Toolkit.dll (로더+내장 코어), out/core.bin, out/core.sig"
