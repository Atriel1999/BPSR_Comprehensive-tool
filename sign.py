#!/usr/bin/env python3
"""코어 서명: python sign.py <비밀열쇠.pem> <core.bin> <버전>  → core.bin 옆에 core.sig 생성.
비밀 열쇠는 저장소에 넣지 않는다 (개발자 PC 에만 보관)."""
import sys, hashlib, base64, os
from cryptography.hazmat.primitives import serialization, hashes
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature

MAGIC = "BPSR-TOOLKIT-CORE"
key_path, bin_path, ver = sys.argv[1], sys.argv[2], sys.argv[3].lstrip("v")
key = serialization.load_pem_private_key(open(key_path, "rb").read(), password=None)
data = open(bin_path, "rb").read()
h = hashlib.sha256(data).hexdigest()
msg = f"{MAGIC}\n{ver}\n{h}".encode()
r, s = decode_dss_signature(key.sign(msg, ec.ECDSA(hashes.SHA256())))
sig = base64.b64encode(r.to_bytes(32, "big") + s.to_bytes(32, "big")).decode()
out = os.path.join(os.path.dirname(bin_path), "core.sig")
open(out, "w", newline="\n").write(f"{MAGIC}\n{ver}\n{h}\n{sig}\n")
print("signed", ver, h[:16], "->", out)
