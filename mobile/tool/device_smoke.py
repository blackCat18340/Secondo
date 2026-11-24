"""Operate a connected Android receiver while the Windows protocol smoke test runs.

Pass --usb after the address to test protocol traffic through ADB USB forwarding.
No pairing token is printed or written to disk.
"""
import json
import os
from pathlib import Path
import re
import subprocess
import struct
import sys
import time
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
serial, address = sys.argv[1:3]
usb = '--usb' in sys.argv[3:]
transport = 'USB' if usb else 'Wi-Fi'
output = ROOT / "artifacts" / "flutter-migration" / ('usb-startup' if usb else 'wifi-startup')
output.mkdir(parents=True, exist_ok=True)
adb = [str(ROOT / ".tools/android-sdk/platform-tools/adb.exe"), "-s", serial]


def command(*args):
    return subprocess.check_output(adb + list(args))


def nodes():
    # A protocol acknowledgement can reach Windows before Flutter publishes
    # the next frame's accessibility tree. Wait for the announced mode.
    phase = globals().get('line', '')
    for attempt in range(10):
        command("shell", "uiautomator", "dump", "/data/local/tmp/screenbridge-flutter.xml")
        ui = list(ET.fromstring(command("shell", "cat", "/data/local/tmp/screenbridge-flutter.xml")).iter("node"))
        if phase.startswith('DECK:'):
            ready = any(n.get('clickable') == 'true' and 'Flutter connected' in n.get('content-desc', '') for n in ui)
        elif phase.startswith('TOUCHPAD:'):
            ready = any(n.get('content-desc') in ('Touchpad', '\u89f8\u63a7\u677f') for n in ui)
        elif phase.startswith('PAIR CODE'):
            expected = re.search(r'PAIR CODE (\d{6})', phase)[1]
            ready = any(n.get('content-desc') == expected for n in ui)
        else:
            ready = True
        if ready:
            return ui
        time.sleep(.2)
    raise RuntimeError('The announced phone mode did not become accessible: ' + phase.strip())


def center(node):
    x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds", "")))
    return (x1 + x2) // 2, (y1 + y2) // 2


def tap(node):
    x, y = center(node)
    command("shell", "input", "tap", str(x), str(y))


def capture(name):
    data = command("exec-out", "screencap", "-p")
    (output / f"{name}.png").write_bytes(data)
    return struct.unpack(">II", data[16:24])


command("shell", "input", "keyevent", "KEYCODE_WAKEUP")
command("shell", "am", "start", "-n", "com.screenbridge.client/.MainActivity")
subprocess.run(["dotnet", "build", "mobile/tool/discovery", "--nologo", "--verbosity", "quiet"], cwd=ROOT, check=True)
user = command('shell','am','get-current-user').decode().strip() if usb else None
port = command('forward','tcp:0',f'localabstract:screenbridge_{user}').decode().strip() if usb else None
if not (output / "test-pattern.h264").exists():
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                    "testsrc2=size=640x360:rate=30", "-t", "2", "-c:v", "libx264", "-preset", "ultrafast",
                    "-tune", "zerolatency", "-pix_fmt", "yuv420p", "-bf", "0", "-x264-params",
                    "aud=1:repeat-headers=1:keyint=30:min-keyint=30:scenecut=0", "-f", "h264", "-y",
                    str(output / "test-pattern.h264")], check=True)
if not (output / "test-pattern.mp4").exists():
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-r", "30", "-i",
                    str(output / "test-pattern.h264"), "-c", "copy", "-movflags", "+faststart", "-y",
                    str(output / "test-pattern.mp4")], check=True)
process = subprocess.Popen(
    ["dotnet", "run", "--project", "mobile/tool/discovery", "--no-build", "--",
     '--smoke-usb' if usb else '--smoke', port if usb else address,
     str(output / "test-pattern.h264")], cwd=ROOT,
    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8",
)
lines = []
try:
    for line in process.stdout:
        print(line, end="", flush=True)
        lines.append(line)
        if line.startswith("PAIR CODE"):
            expected = re.search(r"PAIR CODE (\d{6})", line)[1]
            ui = nodes()
            actual = [n.get("content-desc") for n in ui
                      if re.fullmatch(r"\d{6}", n.get("content-desc", ""))]
            if actual != [expected]:
                raise RuntimeError(f"Pairing codes differ: {actual}; nothing approved")
            capture("android-pairing")
            for node in ui:
                if node.get("checkable") == "true" and node.get("checked") == "true":
                    tap(node)
            tap(next(n for n in ui if n.get("clickable") == "true" and
                     n.get("content-desc") in ("代碼相同，配對", "Codes match · Pair")))
        elif line.startswith("DECK:"):
            ui = nodes()
            capture("android-deck")
            key = next(n for n in ui if n.get("clickable") == "true" and
                       "Flutter connected" in n.get("content-desc", ""))
            tap(key)
            time.sleep(1.2)
            tap(key)
            tap(key)
            time.sleep(1.2)
            x, y = center(key)
            command("shell", "input", "swipe", str(x), str(y), str(x), str(y), "1200")
        elif line.startswith("TOUCHPAD:"):
            ui = nodes()
            capture("android-touchpad")
            x, y = center(next(n for n in ui if n.get("content-desc") in ("Touchpad", "觸控板")))
            command("shell", "input", "swipe", str(x - 100), str(y), str(x + 100), str(y + 30), "500")
        elif line.startswith("MEDIA:"):
            time.sleep(1)
            capture("android-media-video" if "video/mp4" in line else "android-media")
        elif line.startswith("DISPLAY:"):
            time.sleep(2)
            width, height = capture("android-display")
            from PIL import Image
            pixels = list(Image.open(output / 'android-display.png').convert('RGB').resize((160,90)).getdata())
            colorful = sum(max(p)-min(p)>70 and max(p)>100 for p in pixels)
            if colorful < len(pixels)*.15:
                raise RuntimeError('The decoded display test pattern is missing or black')
            command("shell", "input", "tap", str(width // 2), str(height // 2))
    code = process.wait(timeout=5)
    (output / "device-check.log").write_text("".join(lines), encoding="utf-8")
    if code != 0:
        capture("android-failure")
        raise RuntimeError(f"Windows device check failed with exit code {code}")
    (output / "device-check.json").write_text(json.dumps({
        "device": serial, "transport": transport, "usbUsage": "protocol, input and screenshots" if usb else "input and screenshots only",
        "platform": "Android", "build": int(re.search(r"version: .*\+(\d+)", (ROOT / "mobile/pubspec.yaml").read_text())[1]), "status": "passed",
        "checks": [line.strip() for line in lines if line.startswith("PASS:")],
    }, indent=2), encoding="utf-8")
finally:
    if process.poll() is None:
        if os.name == 'nt':
            subprocess.run(['taskkill','/PID',str(process.pid),'/T','/F'], capture_output=True)
        else:
            process.terminate()
        process.wait(timeout=10)
    (output / 'device-check.log').write_text(''.join(lines),encoding='utf-8')
    command("shell", "rm", "-f", "/data/local/tmp/screenbridge-flutter.xml")
    if port:
        command('forward','--remove',f'tcp:{port}')
    for name in ("test-pattern.h264", "test-pattern.mp4"):
        (output / name).unlink(missing_ok=True)
