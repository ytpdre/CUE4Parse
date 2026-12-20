"""Inject a DLL into a running process by name (Windows, ctypes only)."""
import ctypes
import subprocess
import sys
from ctypes import wintypes

PROCESS_ALL_ACCESS = 0x1F0FFF
MEM_COMMIT_RESERVE = 0x3000
PAGE_RW = 0x04

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.VirtualAllocEx.restype = ctypes.c_void_p
k32.VirtualAllocEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, wintypes.DWORD, wintypes.DWORD]
k32.WriteProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.GetModuleHandleW.restype = wintypes.HMODULE
k32.GetProcAddress.restype = ctypes.c_void_p
k32.GetProcAddress.argtypes = [wintypes.HMODULE, ctypes.c_char_p]
k32.CreateRemoteThread.restype = wintypes.HANDLE
k32.CreateRemoteThread.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
k32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]


def pids_of(names):
    ps = (
        "Get-Process -Name " + ",".join(names) +
        " -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }"
    )
    try:
        out = subprocess.check_output(["powershell", "-NoProfile", "-Command", ps], text=True)
    except subprocess.CalledProcessError:
        return []
    return [int(x) for x in out.split() if x.strip().isdigit()]


def inject(pid, dll_path):
    h = k32.OpenProcess(PROCESS_ALL_ACCESS, False, pid)
    if not h:
        print(f"[inject] open failed pid={pid} err={ctypes.get_last_error()}")
        return False
    buf = (ctypes.c_wchar * (len(dll_path) + 1))(*dll_path)
    size = ctypes.sizeof(buf)
    addr = k32.VirtualAllocEx(h, None, size, MEM_COMMIT_RESERVE, PAGE_RW)
    if not addr:
        print(f"[inject] alloc failed pid={pid}")
        return False
    written = ctypes.c_size_t(0)
    ok = k32.WriteProcessMemory(h, addr, buf, size, ctypes.byref(written))
    if not ok:
        print(f"[inject] write failed pid={pid} err={ctypes.get_last_error()}")
        return False
    load = k32.GetProcAddress(k32.GetModuleHandleW("kernel32.dll"), b"LoadLibraryW")
    tid = wintypes.DWORD(0)
    th = k32.CreateRemoteThread(h, None, 0, ctypes.c_void_p(load), addr, 0, ctypes.byref(tid))
    if not th:
        print(f"[inject] thread failed pid={pid} err={ctypes.get_last_error()}")
        return False
    k32.WaitForSingleObject(th, 30000)
    print(f"[inject] LoadLibraryW called in pid={pid}")
    return True


def main():
    dll = sys.argv[1] if len(sys.argv) > 1 else r"D:\dumper\Dumper-7.dll"
    names = sys.argv[2].split(",") if len(sys.argv) > 2 else ["UnrealGame", "MyProject"]
    pids = pids_of(names)
    print(f"[inject] targets={pids} dll={dll}")
    if not pids:
        print("[inject] no process")
        return 1
    rc = 0
    for pid in pids:
        if not inject(pid, dll):
            rc = 2
    return rc


if __name__ == "__main__":
    sys.exit(main())
