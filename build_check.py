import subprocess
import sys

result = subprocess.run(
    ["dotnet", "build", "BluetoothBatteryTray.csproj"],
    cwd=".",
    text=True,
)
sys.exit(result.returncode)
