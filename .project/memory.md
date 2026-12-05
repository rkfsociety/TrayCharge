# Память проекта

- Подтверждено на HUAWEI FreeClip 2: Windows публикует HFP-заряд как PnP-свойство `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` (BYTE) на узле `Hands-Free AG`; его Bluetooth-адрес нужно сопоставлять с адресом из Bluetooth API. Свойство `System.Devices.BatteryLife` для этой модели заряд не возвращало.
- Подтверждено на HUAWEI FreeClip 2: PnP-свойство категории устройства `{78C34FC8-104A-4ACA-9EA4-524D52996E57} 90` содержит `Audio.Headphone`; его можно читать из списка Bluetooth PnP-устройств и сопоставлять по адресу.
- Подтверждено: проект нацелен на `net10.0-windows10.0.22621.0`. .NET 8 завершил поддержку 10 ноября 2026 года; переход на .NET 10 LTS сделан для поддерживаемых будущих выпусков. [Политика поддержки .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- Подтверждено: пользовательский файл выпуска — автономный однофайловый `TrayCharge.exe` для `win-x64`; установка .NET Runtime и Python не нужна.
- Решение: релизный однофайловый `TrayCharge.exe` при запуске устанавливается в `%LOCALAPPDATA%\TrayCharge\TrayCharge.exe`; автообновление заменяет именно этот файл.
- Подтверждено на подключённых USB-приёмниках: AJAZZ `3151:5007` (`FFFF:0002`) вернул 80% после feature poll `00 F7`, затем feature report `05`; в Windows заряд находится в байте 3, 0 означает нет активного уровня, charging flag не сообщается. Razer Barracuda X 2021 `1532:0536` открывает HID `MI_03`, `FF00:0001`, feature length 64; BSV2-совместимый запрос `FF 0A 00 FD 04 12 F1 02 05` пока ответил `FF 01 00...` без заряда.
- Источник правил автоматических версий, выпусков и удаления старых тегов: `.project/rules.md`; реализация: `.github/workflows/release.yml` и `.github/scripts/release.ps1`.
