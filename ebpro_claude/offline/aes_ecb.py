"""纯 Python AES-128-ECB（零依赖，跨平台）。

.emtp/.cmtp 容器正文是 AES-128-ECB 密文（见 docs/EMTP_FORMAT.md）。
Windows 上可用 BCrypt 加速，但纯 Python 实现保证 Linux/CI 也能
解包/打包并做逐字节往返验证。性能：约数 MB/s，工程文件可接受；
大工程批量处理时优先走引擎或系统库。
"""

# S-box 由 GF(2^8) 求逆 + 仿射变换生成，避免手抄表出错
def _gf_mul(a, b):
    p = 0
    for _ in range(8):
        if b & 1:
            p ^= a
        hi = a & 0x80
        a = (a << 1) & 0xFF
        if hi:
            a ^= 0x1B
        b >>= 1
    return p


def _gf_inv(a):
    if a == 0:
        return 0
    # a^254
    result, base, exp = 1, a, 254
    while exp:
        if exp & 1:
            result = _gf_mul(result, base)
        base = _gf_mul(base, base)
        exp >>= 1
    return result


def _rotl8(x, n):
    return ((x << n) | (x >> (8 - n))) & 0xFF


_SBOX = []
for _i in range(256):
    _inv = _gf_inv(_i)
    _SBOX.append(_inv ^ _rotl8(_inv, 1) ^ _rotl8(_inv, 2)
                 ^ _rotl8(_inv, 3) ^ _rotl8(_inv, 4) ^ 0x63)
_INV_SBOX = [0] * 256
for _i, _v in enumerate(_SBOX):
    _INV_SBOX[_v] = _i
_RCON = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80, 0x1B, 0x36]


def _expand_key(key):
    if len(key) != 16:
        raise ValueError("AES-128 密钥必须 16 字节")
    words = [list(key[i:i + 4]) for i in range(0, 16, 4)]
    for i in range(4, 44):
        temp = list(words[i - 1])
        if i % 4 == 0:
            temp = [_SBOX[temp[1]] ^ _RCON[i // 4 - 1],
                    _SBOX[temp[2]], _SBOX[temp[3]], _SBOX[temp[0]]]
        words.append([words[i - 4][j] ^ temp[j] for j in range(4)])
    return words  # 44 words, round r uses words[4r:4r+4]


def _add_round_key(state, words, rnd):
    for c in range(4):
        w = words[rnd * 4 + c]
        for r in range(4):
            state[r + 4 * c] ^= w[r]


def _sub_bytes(state, box):
    for i in range(16):
        state[i] = box[state[i]]


def _shift_rows(state):
    s = state[:]
    for r in range(4):
        for c in range(4):
            state[r + 4 * c] = s[r + 4 * ((c + r) % 4)]


def _inv_shift_rows(state):
    s = state[:]
    for r in range(4):
        for c in range(4):
            state[r + 4 * c] = s[r + 4 * ((c - r) % 4)]


def _mix_columns(state):
    for c in range(4):
        i = 4 * c
        a = state[i:i + 4]
        state[i] = _gf_mul(a[0], 2) ^ _gf_mul(a[1], 3) ^ a[2] ^ a[3]
        state[i + 1] = a[0] ^ _gf_mul(a[1], 2) ^ _gf_mul(a[2], 3) ^ a[3]
        state[i + 2] = a[0] ^ a[1] ^ _gf_mul(a[2], 2) ^ _gf_mul(a[3], 3)
        state[i + 3] = _gf_mul(a[0], 3) ^ a[1] ^ a[2] ^ _gf_mul(a[3], 2)


def _inv_mix_columns(state):
    for c in range(4):
        i = 4 * c
        a = state[i:i + 4]
        state[i] = _gf_mul(a[0], 14) ^ _gf_mul(a[1], 11) ^ _gf_mul(a[2], 13) ^ _gf_mul(a[3], 9)
        state[i + 1] = _gf_mul(a[0], 9) ^ _gf_mul(a[1], 14) ^ _gf_mul(a[2], 11) ^ _gf_mul(a[3], 13)
        state[i + 2] = _gf_mul(a[0], 13) ^ _gf_mul(a[1], 9) ^ _gf_mul(a[2], 14) ^ _gf_mul(a[3], 11)
        state[i + 3] = _gf_mul(a[0], 11) ^ _gf_mul(a[1], 13) ^ _gf_mul(a[2], 9) ^ _gf_mul(a[3], 14)


def _encrypt_block(block, words):
    state = list(block)
    _add_round_key(state, words, 0)
    for rnd in range(1, 10):
        _sub_bytes(state, _SBOX)
        _shift_rows(state)
        _mix_columns(state)
        _add_round_key(state, words, rnd)
    _sub_bytes(state, _SBOX)
    _shift_rows(state)
    _add_round_key(state, words, 10)
    return bytes(state)


def _decrypt_block(block, words):
    state = list(block)
    _add_round_key(state, words, 10)
    for rnd in range(9, 0, -1):
        _inv_shift_rows(state)
        _sub_bytes(state, _INV_SBOX)
        _add_round_key(state, words, rnd)
        _inv_mix_columns(state)
    _inv_shift_rows(state)
    _sub_bytes(state, _INV_SBOX)
    _add_round_key(state, words, 0)
    return bytes(state)


def _pure_encrypt(data, key):
    words = _expand_key(key)
    return b"".join(_encrypt_block(data[i:i + 16], words)
                    for i in range(0, len(data), 16))


def _pure_decrypt(data, key):
    words = _expand_key(key)
    return b"".join(_decrypt_block(data[i:i + 16], words)
                    for i in range(0, len(data), 16))


# ---- 快速后端：pycryptodome / cryptography / Windows BCrypt / OpenSSL ----
_BACKEND = None


def _load_backend():
    global _BACKEND
    if _BACKEND is not None:
        return _BACKEND
    try:
        from Crypto.Cipher import AES
        _BACKEND = ("pycryptodome",
                    lambda d, k, enc: AES.new(k, AES.MODE_ECB).encrypt(d)
                    if enc else AES.new(k, AES.MODE_ECB).decrypt(d))
        return _BACKEND
    except ImportError:
        pass
    try:
        from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

        def _run(d, k, enc):
            c = Cipher(algorithms.AES(k), modes.ECB())
            ctx = c.encryptor() if enc else c.decryptor()
            return ctx.update(d) + ctx.finalize()
        _BACKEND = ("cryptography", _run)
        return _BACKEND
    except ImportError:
        pass
    import ctypes
    import ctypes.util
    import sys
    if sys.platform == "win32":
        try:
            bcrypt = ctypes.WinDLL("bcrypt")

            def _run(d, k, enc):
                alg = ctypes.c_void_p()
                if bcrypt.BCryptOpenAlgorithmProvider(
                        ctypes.byref(alg), "AES", None, 0) != 0:
                    raise OSError("BCryptOpenAlgorithmProvider 失败")
                try:
                    mode = "ChainingModeECB".encode("utf-16-le")
                    bcrypt.BCryptSetProperty(alg, "ChainingMode", mode, len(mode), 0)
                    key_obj = ctypes.c_void_p()
                    if bcrypt.BCryptGenerateSymmetricKey(
                            alg, ctypes.byref(key_obj), None, 0, k, len(k), 0) != 0:
                        raise OSError("BCryptGenerateSymmetricKey 失败")
                    try:
                        out = ctypes.create_string_buffer(len(d))
                        done = ctypes.c_ulong()
                        fn = bcrypt.BCryptEncrypt if enc else bcrypt.BCryptDecrypt
                        if fn(key_obj, d, len(d), None, None, 0,
                              out, len(d), ctypes.byref(done), 0) != 0:
                            raise OSError("BCrypt 加解密失败")
                        return out.raw[:done.value]
                    finally:
                        bcrypt.BCryptDestroyKey(key_obj)
                finally:
                    bcrypt.BCryptCloseAlgorithmProvider(alg, 0)
            _BACKEND = ("windows-bcrypt", _run)
            return _BACKEND
        except Exception:
            pass
    libname = ctypes.util.find_library("crypto")
    if libname:
        try:
            lib = ctypes.CDLL(libname)
            lib.EVP_CIPHER_CTX_new.restype = ctypes.c_void_p
            lib.EVP_CIPHER_CTX_new.argtypes = []
            lib.EVP_aes_128_ecb.restype = ctypes.c_void_p
            lib.EVP_aes_128_ecb.argtypes = []
            for _fn in ("EVP_EncryptInit_ex", "EVP_DecryptInit_ex"):
                getattr(lib, _fn).restype = ctypes.c_int
                getattr(lib, _fn).argtypes = [ctypes.c_void_p, ctypes.c_void_p,
                                              ctypes.c_void_p, ctypes.c_char_p,
                                              ctypes.c_char_p]
            for _fn in ("EVP_EncryptUpdate", "EVP_DecryptUpdate"):
                getattr(lib, _fn).restype = ctypes.c_int
                getattr(lib, _fn).argtypes = [ctypes.c_void_p, ctypes.c_void_p,
                                              ctypes.POINTER(ctypes.c_int),
                                              ctypes.c_char_p, ctypes.c_int]
            lib.EVP_CIPHER_CTX_set_padding.restype = ctypes.c_int
            lib.EVP_CIPHER_CTX_set_padding.argtypes = [ctypes.c_void_p, ctypes.c_int]
            lib.EVP_CIPHER_CTX_free.argtypes = [ctypes.c_void_p]

            def _run(d, k, enc):
                ctx = lib.EVP_CIPHER_CTX_new()
                try:
                    fn = lib.EVP_EncryptInit_ex if enc else lib.EVP_DecryptInit_ex
                    if fn(ctx, lib.EVP_aes_128_ecb(), None, k, None) != 1:
                        raise OSError("EVP Init 失败")
                    lib.EVP_CIPHER_CTX_set_padding(ctx, 0)
                    out = ctypes.create_string_buffer(len(d) + 16)
                    out_len = ctypes.c_int()
                    upd = lib.EVP_EncryptUpdate if enc else lib.EVP_DecryptUpdate
                    if upd(ctx, out, ctypes.byref(out_len), d, len(d)) != 1:
                        raise OSError("EVP Update 失败")
                    return out.raw[:out_len.value]
                finally:
                    lib.EVP_CIPHER_CTX_free(ctx)
            # 自检一遍再启用
            assert _run(b"\x00" * 16, b"\x00" * 16, True).hex() == \
                "66e94bd4ef8a2c3b884cfa59ca342b2e"
            _BACKEND = ("openssl-evp", _run)
            return _BACKEND
        except Exception:
            pass
    _BACKEND = ("pure-python",
                lambda d, k, enc: _pure_encrypt(d, k) if enc else _pure_decrypt(d, k))
    return _BACKEND


def backend_name():
    return _load_backend()[0]


def aes128_ecb_encrypt(data, key):
    if len(data) % 16:
        raise ValueError("ECB 数据长度必须是 16 字节整数倍")
    if not data:
        return b""
    return _load_backend()[1](data, key, True)


def aes128_ecb_decrypt(data, key):
    if len(data) % 16:
        raise ValueError("ECB 数据长度必须是 16 字节整数倍")
    if not data:
        return b""
    return _load_backend()[1](data, key, False)
