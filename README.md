# Snow in your Windows

[Русский](#русский) | [English](#english)

## Русский

Снегопад прямо на рабочем столе Windows.

### Возможности

- Падающие снежинки
- Сугробы над панелью задач, которые растут постепенно
- Снеговик, когда снега накопилось много
- Кнопка **Clean** на панели задач, которая убирает снег
- Напоминание «Time to clean the snow!» на одну минуту
- Меню: снеговик, плотность снега, выход

### Установка

1. Скачайте репозиторий (**Code → Download ZIP**) и распакуйте.
2. Запустите `install\install.bat`.

Перед этим `SnowOverlay.exe` должен лежать в корне репозитория. Скрипт копирует файлы в `%APPDATA%\snow_window`, создаёт ярлык **Snow in your Windows** на рабочем столе и запускает программу.

### Управление

- **Левый клик по Clean**: убрать снег.
- **Правый клик по Clean**: открыть меню.

### Удаление

Запустите `uninstall\uninstall.bat`. Он закроет программу, удалит её папку и ярлык.

### Картинки

- `clean.png`: вид кнопки Clean
- `snowman.png`: вид снеговика
- `snowflake.ico`: значок ярлыка

Без них программа использует встроенный вид.

## English

Snowfall right on your Windows desktop.

### Features

- Falling snowflakes
- Snowdrifts above the taskbar that grow gradually
- A snowman once enough snow has piled up
- A **Clean** button on the taskbar that clears the snow
- A "Time to clean the snow!" reminder shown for one minute
- Menu: snowman, snow density, exit (menu labels are in Russian)

### Installation

1. Download the repository (**Code → Download ZIP**) and unpack it.
2. Run `install\install.bat`.

`SnowOverlay.exe` must be in the repository root. The script copies the files to `%APPDATA%\snow_window`, creates a **Snow in your Windows** desktop shortcut and starts the program.

### Controls

- **Left-click Clean**: clear the snow.
- **Right-click Clean**: open the menu.

### Uninstall

Run `uninstall\uninstall.bat`. It closes the program and removes its folder and shortcut.

### Images (optional)

- `clean.png`: the look of the Clean button
- `snowman.png`: the look of the snowman
- `snowflake.ico`: the shortcut icon

Without them the program uses its built-in look.
