# Bluetooth Battery Tray

Небольшое Windows-приложение для системного трея, которое показывает заряд подключённых Bluetooth-устройств.

## Скачать и запустить

Скачайте [последний выпуск TrayCharge](https://github.com/rkfsociety/TrayCharge/releases/latest) и дважды щёлкните `TrayCharge.exe`. Это автономная версия: отдельно устанавливать Python или .NET не нужно. Нужен 64-разрядный Windows 10/11.

После запуска приложение работает в области уведомлений рядом с часами. Дважды щёлкните значок Bluetooth Battery, чтобы открыть список устройств. Правый щелчок по значку открывает меню обновления и выхода.

## Возможности

- список подключённых Bluetooth и Bluetooth LE устройств;
- название, тип подключения и доступный уровень батареи;
- автоматическое обновление раз в минуту;
- ручное обновление через контекстное меню;
- краткая сводка о минимальном заряде во всплывающем тексте tray-иконки;
- закрытие окна прячет его в трей, пункт «Выход» завершает приложение.

> Уровень батареи доступен только для устройств и драйверов, которые передают его Windows. Для некоторых мышей, клавиатур и наушников будет показано «Нет данных».

## Требования

- Windows 10/11;
- .NET 10 SDK для сборки;
- включённый Bluetooth и подключённые устройства.

## Сборка и запуск

Из каталога проекта:

```powershell
dotnet build BluetoothBatteryTray.csproj
dotnet run --project BluetoothBatteryTray.csproj
```

Для создания автономного `.exe` вручную:

```powershell
dotnet publish BluetoothBatteryTray.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:AssemblyName=TrayCharge -p:DebugType=None -p:DebugSymbols=false
```

GitHub Actions автоматически создаёт новый выпуск после каждого push в `main`. Версия повышается по сообщениям коммитов: `feat:` — minor, `BREAKING CHANGE` или `!:` — major, остальные изменения — patch. В GitHub остаются только самый новый выпуск и его тег `vMAJOR.MINOR.PATCH`; предыдущие версионные выпуски и теги удаляются автоматически.

## Ограничения

Приложение использует стандартные API Windows `Windows.Devices.Enumeration`, `BluetoothDevice` и `BluetoothLEDevice`. Оно не устанавливает драйверы и не может получить заряд, если производитель устройства не публикует это свойство в Windows.
