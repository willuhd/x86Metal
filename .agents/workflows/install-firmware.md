# Install firmware into the portable data directory

One-time setup to install the firmware from `test/firmware/Firmware.22.1.0.zip` into `test/build/portable/bis/system/Contents/registered/`.

## Prerequisites

- `test/build/portable/system/prod.keys` and `test/build/portable/system/title.keys` must already exist (run the **build** and **keys-copy** workflows first).
- `test/firmware/Firmware.22.1.0.zip` must exist.

## Steps

Run from project root: `/Volumes/thinkplus/Code/x86Metal`.

```bash
# Launch .app with --install-firmware + --root-data-dir; the app installs firmware, prints "Firmware installed successfully", and stays in the Avalonia main window.
test/build/Ryujinx.app/Contents/MacOS/Ryujinx \
    --root-data-dir "$(pwd)/test/build/portable" \
    --install-firmware "$(pwd)/test/firmware/Firmware.22.1.0.zip" \
    > test/logs/firmware_install.log 2>&1 &
PID=$!
echo "Install pid=$PID"
```

## Capturing the right moment to quit

The Ryujinx main window stays open after a successful firmware install. The agent (or any wrapper) should:

1. Poll for the firmware-installed marker file: `test/build/portable/bis/system/Contents/registered/*/normal.istorage` (or just a non-empty dir).
2. Once detected, send `SIGTERM` to the install process (`kill -TERM $PID`) and wait up to 5s for shutdown.

Or simply: after confirming the registered/ directory has firmware contents, kill the process. The app does not need to stay alive after install — it only needs to perform the install.

```bash
# Wait for firmware files to appear
for i in $(seq 1 60); do
    if [ -n "$(ls -A /Volumes/thinkplus/Code/x86Metal/test/build/portable/bis/system/Contents/registered/ 2>/dev/null)" ]; then
        echo "Firmware installed."
        break
    fi
    sleep 1
done
kill -TERM $PID 2>/dev/null
wait $PID 2>/dev/null || true
```

## Verifying install

```bash
ls -la test/build/portable/bis/system/Contents/registered/
ls -la test/build/portable/bis/system/Contents/registered/*/
```

The install creates ~150 small `.nca` files inside a per-version subdirectory.
