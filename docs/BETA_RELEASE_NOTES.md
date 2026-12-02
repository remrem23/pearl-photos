# Pearl Photos 0.9.0 Beta 14

English below.

## По-русски

Спасибо, что пробуете Pearl Photos. Это бета: программа почти готова, но в ней ещё будут ошибки. Ваши фото Pearl не меняет и ничего не удаляет навсегда без вашего решения.

### Как начать

1. Запустите `PearlPhotos-0.9.0-beta.14-setup.exe`. Права администратора не нужны: Pearl ставится только для вас, в `%LOCALAPPDATA%\Programs\Pearl Photos`. .NET и другие программы ставить не нужно.
2. Мастер установки спросит папку и ярлык на рабочем столе. Медиатека Pearl по умолчанию будет на том же диске, поэтому выберите диск, где много места. На последней странице оставьте галочку «Открывать фото в Pearl Photos», если хотите открывать фото двойным щелчком в Pearl. Windows откроет страницу «Приложения по умолчанию»: там нажмите «Установить по умолчанию». Видео остаются в своей программе.
3. При первом запуске Pearl предложит папку для медиатеки в корне диска, куда установлена программа: например, `D:\Pearl Photos Library` (если имя занято — «Pearl Photos Library 2»). Для zip — на диске, куда вы его распаковали. Под полем видно, сколько места свободно на диске; если меньше 20 ГБ, Pearl предложит диск, где места больше. Можно выбрать другую пустую папку или папку, где уже есть медиатека Pearl.
   Медиатеку можно держать и внутри папки программы — Pearl один раз переспросит. Удаление и обновление Pearl её не затронут, но если удалить папку программы вручную, каталог пропадёт (фото в ваших папках останутся).
4. Если галочку «Открывать фото» вы сняли, Pearl один раз спросит то же самое после выбора медиатеки. «Не сейчас» ничего не меняет; позже это можно сделать в настройках.
5. Для начала добавьте небольшую папку с фото.
6. Крестик окна сворачивает Pearl в трей (значок рядом с часами): превью и импорт доделываются в фоне. Закрыть Pearl совсем — правой кнопкой по значку → «Выйти». Если хотите, чтобы крестик закрывал Pearl, — «Настройки» → «Общие» → «При закрытии окна». Сам с Windows Pearl не запускается.

Без установщика: распакуйте `PearlPhotos-0.9.0-beta.14-win-x64.zip` в любую папку и запустите `Desktop\PearlPhotos.Desktop.exe`.

### Где что лежит

- **Медиатека** — в папке, которую вы выбрали. Там каталог, миниатюры, корзина и журналы.
- **Ваши фото.** «Добавить папку» оставляет файлы там, где они лежат: Pearl их не копирует и не меняет. Импорт с iPhone копирует снимки в выбранную вами папку.
- **Настройки** — в `%LOCALAPPDATA%\Pearl Photos\settings.json`.
- **Журнал работы Pearl** — файлы `pearl-ГГГГ-ММ-ДД.log` в папке `Logs` медиатеки (пока медиатека не открыта — в `%LOCALAPPDATA%\PearlPhotos\Logs`). Pearl хранит их 14 дней, более старые удаляются автоматически. В журнале нет ваших фото, только что делала программа.

### Как обновиться

Запустите установщик новой версии: он заменит программу, а медиатека и настройки останутся на месте, и Pearl откроет ту же медиатеку. Перед обновлением каталога Pearl автоматически делает его копию. С zip — распакуйте новую версию поверх старой.

Pearl может сообщить, что вышла новая версия. Один раз появится вопрос: «Проверять раз в день, нет ли новой версии Pearl?» Если ответить «Да, проверять», Pearl раз в день узнаёт у GitHub только номер последней версии — о вас и ваших фото ничего не отправляется. Без вашего «да» Pearl в интернет не выходит. Передумать можно в «Настройки» → «Общие» → «Обновления»; там же есть «Проверить сейчас».
Когда выйдет новая версия, вверху окна и в меню значка в трее появится «Доступна новая версия: Pearl Photos …» с кнопками «Установить», «Что нового» и «Пропустить эту версию». «Установить» скачает установщик, сверит его с опубликованным, спросит разрешения и закроет Pearl перед установкой. У zip-версии вместо этого кнопка «Скачать» открывает страницу выпуска.

### Как удалить

«Параметры» → «Приложения» → «Установленные приложения» → Pearl Photos → «Удалить». Удаляются программа, её ярлыки и то, что фото открываются в Pearl. Ваша медиатека, фото и настройки остаются на месте, даже если медиатека лежит внутри папки программы: удаление убирает только файлы самой программы.

### Что Pearl умеет

- Показывать папки с фото и видео без копирования. Сетка появляется сразу, пока Pearl ещё читает папку. Новые и удалённые файлы Pearl замечает автоматически.
- Импорт с iPhone по кабелю.
- Live Photo: фото и его короткий ролик — один снимок.
- DVD (папка `VIDEO_TS`, например семейные кассеты) — одним фильмом.
- Просмотр фото и видео, быстрый просмотр файла из Проводника. Анимированные GIF играют.
- Резервные копии (левое меню): Pearl копирует фото и видео на другой диск, USB-диск или в сетевую папку и автоматически докопирует новое, пока работает. Копия открывается в Проводнике и без Pearl.
- Поиск по имени файла и камере, в том числе по-русски. Фильтры, Избранное, альбомы.
- Дубликаты: поиск точных копий файлов. Можно отметить группы галочками и убрать лишние копии разом.
- Похожие снимки (левое меню, «Управление»): серии кадров и копии одного снимка, по месяцам. Pearl только находит их, а что оставить, решаете вы: ничего не отмечается заранее. Ничего не удаляется навсегда — убранные снимки уходят в корзину Pearl, и оттуда их можно вернуть.
- «Места» (левое меню): фото и видео на карте мира по месту, записанному в них, — плоская карта или глобус, шкала лет, снимки места по месяцам. Карта мира встроена и работает без интернета.
- «Люди» (левое меню): Pearl находит лица на снимках и собирает их в людей — вы даёте имена, а в сомнительных случаях Pearl спрашивает «Это Аня?». Поиск по именам, рамки лиц в просмотре, «Отметить лицо», если Pearl его не нашёл. Раздел выключен, пока вы его не включите; лица ищутся только на вашем компьютере, и «Выключить и стереть данные о лицах» в Настройках убирает всё.
- Корзина: ничего не удаляется навсегда без вашего решения.
- Копии каталога и восстановление из них, проверка состояния медиатеки.
- Всё работает на вашем компьютере: без аккаунта и без облака. Pearl выходит в интернет только для проверки новой версии, и только если вы это разрешили, — и ничего о вас не отправляет. Карту «Мест» рисует движок Microsoft Edge WebView2 из Windows: пока карта открыта, сам движок может связываться с серверами Microsoft; Pearl через него ничего не отправляет.

### Чего пока нет

- Облака и редактора нет. Лиц в видео пока нет. Подробных карт стран в «Местах» пока нет — они появятся позже.
- Для видео iPhone (HEVC) Windows нужно расширение «Расширения для видео HEVC» из Microsoft Store (на многих компьютерах оно уже стоит). Без него Pearl покажет подсказку, а файл останется целым. В Windows N нужен ещё Media Feature Pack.

### Импорт с iPhone

Перед первым импортом проверьте на iPhone две настройки (Pearl покажет их при первом подключении каждого iPhone):

1. **Все снимки на телефоне:** «Настройки» → ваше имя → iCloud → «Фото» (в iOS 27 и новее — затем «Хранилище iPhone») → «Загрузка и сохранение оригиналов». При «Оптимизации хранилища» часть снимков лежит только в iCloud, и по кабелю iPhone их не отдаёт.
2. **Оригиналы, а не копии:** «Настройки» → «Приложения» → «Фото» → «Перенос на Mac или ПК» → «Переносить оригиналы».

Если Pearl видит не все снимки, обычно причина одна из четырёх. Подробности — в блоке «Не все снимки? Что проверить» на странице «Импорт с iPhone».

- **Снимки только в iCloud.** Нужен пункт 1 выше, потом дождитесь загрузки.
- **iPhone показал список не полностью.** Отключите кабель, заблокируйте и разблокируйте iPhone, подключите снова и нажмите «Проверить снова».
- **iPhone отдаёт копии.** Нужен пункт 2 выше.
- **Windows не видит iPhone.** Нажмите на iPhone «Доверять», поставьте приложение «Устройства Apple» из Microsoft Store или попробуйте другой кабель.

Число в «Фото» на iPhone включает снимки из iCloud и «Недавно удаленные», поэтому оно бывает больше, чем видит компьютер. Live Photo в Pearl — один снимок, а в Проводнике — два файла.

### Если что-то пошло не так

1. Нажмите «Сообщить о проблеме» вверху окна Pearl и опишите, что вы делали, что ожидали и что получилось.
2. Нажмите «Отправить разработчику». Pearl соберёт один файл отчёта (`Pearl-report-….zip`: журналы за 14 дней, ваше описание, журналы сбоев и диагностический отчёт — перед этим Pearl покажет, что в него войдёт) и покажет его в Проводнике. Pearl ничего никуда не отправляет: файл отправляете вы.
3. Перетащите этот файл в чат с ботом https://t.me/PearlPhotosBot. Скриншот тоже очень помогает.
4. Журналы можно открыть и самому: «Состояние медиатеки» → «Открыть папку журналов». Там же «Экспорт диагностического отчёта…». Если в Pearl произошёл сбой, журналы сбоев лежат в `Logs\DesktopCrashes` медиатеки, а если медиатека не открылась — в `%LOCALAPPDATA%\PearlPhotos\Logs\DesktopCrashes`.

## In English

Thank you for trying Pearl Photos. This is a beta: it is nearly done, but it still has bugs. Pearl never changes your photos and never deletes anything for good on its own.

### Getting started

1. Run `PearlPhotos-0.9.0-beta.14-setup.exe`. No administrator rights: Pearl is installed for you only, in `%LOCALAPPDATA%\Programs\Pearl Photos`. No .NET or anything else to set up.
2. The setup asks for the folder and a desktop shortcut. Pearl's library goes on the same drive by default, so choose a drive with plenty of space. On its last page, keep "Open photos with Pearl Photos" ticked to open photos in Pearl with a double click. Windows opens its "Default apps" page: choose "Set default" there. Videos keep their program.
3. On first start Pearl offers a folder for the library at the root of the drive the program is on, for example `D:\Pearl Photos Library` ("Pearl Photos Library 2" if the name is taken). With the zip, on the drive you unzipped it to. The free space on that drive is shown under the field; below 20 GB Pearl offers a drive with more room. You can choose another empty folder, or a folder that already holds a Pearl library.
   The library may also live inside the program folder; Pearl asks once. Uninstalling or updating Pearl leaves it as it is, but if the program folder is deleted by hand, the catalog goes with it (the photos in your folders stay).
4. If you unticked "Open photos with Pearl Photos", Pearl asks the same once after you choose the library. "Not now" changes nothing; you can do it later in Settings.
5. Start with a small folder of photos.
6. The window's close button puts Pearl in the tray (the icon next to the clock): previews and imports finish in the background. To close Pearl, right-click the icon → "Exit". To make the close button close Pearl, see Settings → General → "When the window is closed". Pearl never starts with Windows by itself.

Without the setup: unzip `PearlPhotos-0.9.0-beta.14-win-x64.zip` anywhere and run `Desktop\PearlPhotos.Desktop.exe`.

### Where things are

- **The library** is in the folder you chose: the catalog, thumbnails, Trash and logs.
- **Your photos.** "Add folder" leaves the files where they are: Pearl does not copy or change them. iPhone import copies the photos to the folder you choose.
- **Settings** are in `%LOCALAPPDATA%\Pearl Photos\settings.json`.
- **Pearl's work log**: `pearl-YYYY-MM-DD.log` files in the library's `Logs` folder (in `%LOCALAPPDATA%\PearlPhotos\Logs` while no library is open). Pearl keeps them 14 days and deletes older ones itself. It holds what Pearl did, none of your photos.

### Updating

Run the new version's setup: it replaces the program; the library and the settings stay, and Pearl opens the same library. Pearl copies the catalog before it updates it. With the zip, unzip the new version over the old one.

Pearl can let you know when a new version is out. It asks once: "Check for a new version of Pearl once a day?" If you choose "Yes, check", Pearl asks GitHub once a day for the latest version number — nothing else, and nothing about you or your photos is sent. Unless you say yes, Pearl never goes online. You can change your mind in Settings → General → Updates, which also has "Check now".
When a new version is out, "Pearl Photos … is available" appears at the top of the window and in the tray icon's menu, with Install, What's new and Skip this version. Install downloads the installer, checks it against the published one, asks you, and closes Pearl before installing. With the zip version, Download opens the release page instead.

### Uninstalling

Settings → Apps → Installed apps → Pearl Photos → Uninstall. The program, its shortcuts and opening photos with Pearl go. Your library, your photos and the settings stay where they are, even a library inside the program folder: the uninstall removes only the program's own files.

### What Pearl does

- Shows folders of photos and videos without copying them. The grid appears at once, while Pearl is still reading the folder. Pearl notices new and removed files by itself.
- iPhone import over a cable.
- Live Photos: a photo and its short movie are one item.
- DVDs (a `VIDEO_TS` folder, for example family tapes) play as one movie.
- Photo and video viewer; quick view of a file opened from File Explorer. Animated GIFs play.
- Backups (left menu): Pearl copies your photos and videos to another drive, a USB drive or a network folder and keeps the copy up to date automatically while it runs. The copy opens in File Explorer without Pearl.
- Search by file name and camera, in any language. Filters, Favorites, albums.
- Finds exact duplicate files. Tick the groups and remove the extra copies in one go.
- Similar photos (left menu, Manage): bursts of shots and copies of one photo, month by month. Pearl only finds them; you decide what to keep, and nothing is marked in advance. Nothing is deleted for good: removed photos go to Pearl Trash, and you can bring them back from there.
- Places (left menu): your photos and videos on a world map, by the place stored in them — a flat map or a globe, a year scale, a place's photos by month. The world map is built in and works without the internet.
- People (left menu): Pearl finds faces in your photos and groups them into people — you give the names, and when unsure Pearl asks "Is this Anna?". Search by names, face frames in the viewer, "Mark a face" when Pearl missed one. People is off until you turn it on; faces are found only on your computer, and "Turn off and erase face data" in Settings removes it all.
- Trash: nothing is deleted for good until you decide.
- Catalog copies and restoring from them, and a library health check.
- Everything stays on your computer: no account, no cloud. Pearl goes online only to check for a new version, and only if you allowed it — and it sends nothing about you. The Places map is drawn by Microsoft Edge WebView2, a part of Windows: while the map is open, WebView2 may connect to Microsoft's servers by itself; Pearl sends nothing through it.

### Not yet

- No cloud or editor. No faces in videos yet. Detailed country maps in Places come later.
- iPhone videos (HEVC) need the "HEVC Video Extensions" from the Microsoft Store (many PCs already have them). Without them Pearl shows a hint, and the file is kept unchanged. Windows N also needs the Media Feature Pack.

### Importing from an iPhone

Before your first import, check two settings on the iPhone (Pearl shows them itself the first time each iPhone is connected):

1. **Every photo on the phone:** Settings → your name → iCloud → Photos (in iOS 27 and later, then iPhone Storage) → Download and Keep Originals. With Optimize iPhone Storage, some photos are only in iCloud, and the iPhone doesn't give them over the cable.
2. **Originals, not copies:** Settings → Apps → Photos → Transfer to Mac or PC → Keep Originals.

If Pearl doesn't see every photo, it is usually one of four reasons. More in "Not every photo? What to check" on the "Import from iPhone" page.

- **Photos only in iCloud.** Step 1 above, then wait for the download.
- **The iPhone showed only part of its list.** Unplug, lock and unlock the iPhone, plug it in again and click Scan again.
- **The iPhone gives copies.** Step 2 above.
- **Windows doesn't see the iPhone.** Tap Trust on the iPhone, install the Apple Devices app from the Microsoft Store, or try another cable.

The count in Photos on the iPhone includes photos in iCloud and Recently Deleted, so it can be higher than what the computer sees. A Live Photo is one photo in Pearl and two files in File Explorer.

### If something goes wrong

1. Press "Report a problem" at the top of Pearl's window and describe what you did, what you expected and what happened.
2. Press "Send to the developer". Pearl gathers one report file (`Pearl-report-….zip`: the logs of 14 days, your note, crash logs and a diagnostic report — Pearl shows what goes in first) and shows it in File Explorer. Pearl itself sends nothing anywhere.
3. Drag that file into the chat with the bot https://t.me/PearlPhotosBot. A screenshot helps a lot too.
4. You can open the logs yourself: "Library health" → "Open logs folder". "Export diagnostic report…" is there too. If Pearl closed with an error, its crash logs are in your library's `Logs\DesktopCrashes` folder, or, if the library did not open, in `%LOCALAPPDATA%\PearlPhotos\Logs\DesktopCrashes`.
