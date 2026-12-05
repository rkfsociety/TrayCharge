# Память проекта

- Подтверждено на HUAWEI FreeClip 2: Windows публикует HFP-заряд как PnP-свойство `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` (BYTE) на узле `Hands-Free AG`; его Bluetooth-адрес нужно сопоставлять с адресом из Bluetooth API. Свойство `System.Devices.BatteryLife` для этой модели заряд не возвращало.
- Подтверждено на HUAWEI FreeClip 2: PnP-свойство категории устройства `{78C34FC8-104A-4ACA-9EA4-524D52996E57} 90` содержит `Audio.Headphone`; его можно читать из списка Bluetooth PnP-устройств и сопоставлять по адресу.
- Подтверждено: проект нацелен на `net10.0-windows10.0.22621.0`. .NET 8 завершил поддержку 10 ноября 2026 года; переход на .NET 10 LTS сделан для поддерживаемых будущих выпусков. [Политика поддержки .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- Подтверждено: пользовательский файл выпуска — автономный однофайловый `TrayCharge.exe` для `win-x64`; установка .NET Runtime и Python не нужна.
- Решение: релизный однофайловый `TrayCharge.exe` при запуске устанавливается в `%LOCALAPPDATA%\TrayCharge\TrayCharge.exe`; автообновление заменяет именно этот файл.
- Источник правил автоматических версий, выпусков и удаления старых тегов: `.project/rules.md`; реализация: `.github/workflows/release.yml` и `.github/scripts/release.ps1`.
