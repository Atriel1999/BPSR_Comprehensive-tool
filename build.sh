#!/usr/bin/env bash
# 종합툴 빌드: out/Stellar.Toolkit.dll
# 필요한 참조 DLL 위치 (게임/프레임워크 파일이라 저장소에는 넣지 않음):
#   DOTNET_REFS  : .NET 6 참조 어셈블리 폴더 (System.Runtime.dll 등)
#   STELLAR_ABS  : Stellar.Abstractions.dll
#   BEPINEX      : 게임의 BepInEx 폴더 (core/0Harmony.dll, core/Il2CppInterop.Runtime.dll, interop/UnityEngine.CoreModule.dll, interop/Il2Cppmscorlib.dll)
#   HARMONY      : 0Harmony.dll (기본값: $BEPINEX/core/0Harmony.dll)
#   CSC          : csc.dll 경로 (예: /usr/lib/dotnet/sdk/8.0.x/Roslyn/bincore/csc.dll)
set -euo pipefail

cd "$(dirname "$0")"
HARMONY="${HARMONY:-${BEPINEX:-}/core/0Harmony.dll}"
: "${DOTNET_REFS:?DOTNET_REFS 를 지정하세요}" "${STELLAR_ABS:?STELLAR_ABS 를 지정하세요}" "${BEPINEX:?BEPINEX 를 지정하세요}" "${CSC:?CSC 를 지정하세요}"
mkdir -p out
RES=""
for f in src/*.png src/Lang.*.json; do RES="$RES -resource:$f,$(basename "$f")"; done
REFS=""
for f in "$DOTNET_REFS"/*.dll; do REFS="$REFS -r:$f"; done
dotnet "$CSC" -nologo -noconfig -nostdlib+ -target:library -optimize+ -nullable:enable -langversion:latest -deterministic \
  -nowarn:CS8600,CS8603,CS8604,CS8618,CS8625,CS8602,CS8601,CS8632,CS0414 \
  -out:out/Stellar.Toolkit.dll $RES $REFS \
  -r:"$STELLAR_ABS" -r:"$HARMONY" -r:"$BEPINEX/interop/UnityEngine.CoreModule.dll" \
  -r:"$BEPINEX/interop/Il2Cppmscorlib.dll" -r:"$BEPINEX/core/Il2CppInterop.Runtime.dll" \
  src/*.cs
echo "built out/Stellar.Toolkit.dll"
