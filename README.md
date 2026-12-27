# Pulse Health Bar

Добавляет индикатор пульса к полосе здоровья персонажа. В настройках можно включить звуковой сигнал при низком здоровье.

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3854841002) · Версия 0.3.12 · Barotrauma 1.15.41.0 · Клиентский мод

## Сборка для Windows

Понадобятся PowerShell 7 и локальная копия игры указанной версии. В корне репозитория укажи путь к папке с Barotrauma.dll и выполни команды.

~~~powershell
$game = 'C:\Steam\steamapps\common\Barotrauma'
.\Build.ps1 -GameDir $game -CheckOnly
.\Build.ps1 -GameDir $game
~~~

Первая команда сборки проверяет код в памяти. Вторая записывает библиотеки в **Pulse Health Bar/bin**. Скопируй папку **Pulse Health Bar** в **LocalMods** игры и включи мод. Если уже установлена версия из Workshop, отключи её перед проверкой локальной копии.

## Исходники

В папке **Pulse Health Bar** находятся исходники C#, манифесты и переводы. Общий код из **Shared** включён в сборку. Для проверки с библиотеками Linux и macOS передай пути к соответствующим установкам игры через -LinuxGameDir и -MacGameDir. Без этих параметров скрипт меняет ссылку на MonoGame в сборке Windows.

Условия использования приведены в [LICENSE.txt](Pulse%20Health%20Bar/LICENSE.txt).