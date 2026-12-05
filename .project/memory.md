# Память проекта

- Подтверждено: проект нацелен на `net10.0-windows10.0.22621.0`. .NET 8 завершил поддержку 10 ноября 2026 года; переход на .NET 10 LTS сделан для поддерживаемых будущих выпусков. [Политика поддержки .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- Подтверждено: пользовательский файл выпуска — автономный однофайловый `TrayCharge.exe` для `win-x64`; установка .NET Runtime и Python не нужна.
- Источник правил автоматических версий, выпусков и удаления старых тегов: `.project/rules.md`; реализация: `.github/workflows/release.yml` и `.github/scripts/release.ps1`.
