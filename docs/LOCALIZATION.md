# Localization (T86, D23)

Pearl speaks English and Russian. Every word a person reads comes from one pair of files:

- `src/PearlPhotos.Core/Localization/Strings.resx`: English (the text Pearl always had, word for word).
- `src/PearlPhotos.Core/Localization/Strings.ru.resx`: Russian, translated by hand, by meaning.

The build writes the `PearlPhotos.Core.Localization.Strings` class from `Strings.resx`. A new word on a page is a new
key in **both** files (a test fails otherwise).

The language is chosen in Settings → General → Language: **Match Windows** (Russian when Windows is in Russian,
otherwise English), English or Русский. It applies when Pearl next starts (`PearlLanguage.Apply` in `App.OnStartup`,
before any window). Tests always run in English (`tests/PearlPhotos.Tests/TestCulture.cs`).

## Using a string

C#:

```csharp
using PearlPhotos.Core.Localization;

StatusMessage = Strings.Library_Opened;                                   // plain text
StatusMessage = PearlText.Format(Strings.Library_OpenedAt, path);           // "Opened {0}."
Summary = PearlText.Plural(Strings.Count_Photos, count);                    // "{0:N0} photo|{0:N0} photos"
Title = PearlText.Plural(Strings.Albums_AddedTo, count, albumName);         // {0} the number, {1} and on the rest
When = PearlText.Date(takenAt, "d MMMM yyyy");                              // "4 November 2026" / "4 ноября 2026"
Month = PearlText.MonthYear(2026, 11);                                      // "November 2026" / "Ноябрь 2026"
```

XAML (the root element declares `xmlns:loc="clr-namespace:PearlPhotos.Core.Localization;assembly=PearlPhotos.Core"`):

```xml
<TextBlock Text="{x:Static loc:Strings.Sidebar_AllPhotos}" />
<TextBlock Text="{Binding Path, StringFormat={x:Static loc:Strings.Details_LibraryPath}}" />
```

Rules:

- **Numbers with a word** go through `PearlText.Plural`, never `count == 1 ? "photo" : "photos"` or glued pieces. The
  resource holds every form, separated by `|`: English `one|other`, Russian `one|few|many` (1 снимок, 2 снимка,
  5 снимков) or a single form when the word does not change (5 фото, 5 видео). `{0}` is the number.
- **Whole sentences**, not pieces: Russian word order differs; `{0}`, `{1}` mark where values go.
- **Dates** for people go through `PearlText.Date` / `PearlText.MonthYear` (Russian month names in Russian). Numbers keep
  Windows' regional format (D20).
- `|` and literal `{` `}` are never part of a normal text (they mean forms and values).
- **Not translated**: diagnostic events and log lines, exception messages meant for developers, command-line output
  (`PearlPhotos.App`), the design capture, performance and benchmark runners, file names and paths, values that code
  compares (page names, `CommandParameter`s, settings keys).

## Glossary (English → Русский)

Approved words; changing one later is a change in `Strings.ru.resx` only.

| English | Русский | Note |
|---|---|---|
| Pearl Photos, Pearl | Pearl Photos, Pearl | Name, not translated. Sentences avoid a past-tense verb with "Pearl" (no gender). |
| Library | Медиатека | As in Apple Photos; "библиотека" reads like books. "Your library" = «ваша медиатека». |
| Home | Главная | |
| All photos | Все фото | |
| Recently added | Недавно добавленные | |
| Favorites; Add to favorites | Избранное; Добавить в избранное | |
| Album, Albums, New album | Альбом, Альбомы, Новый альбом | |
| People, Places | Люди, Места | |
| Later (badge) | Скоро | |
| Photo, photos (with a number) | фото | Does not change: 1 фото, 5 фото. |
| Video, videos | видео | Does not change. |
| Item, items | снимок, снимка, снимков | A photo or a video, one tile of All photos (a Live Photo with its movie is one). The owner's word (T121): the main number everywhere is снимки, as in the grid; then «фото» and «видео» for the kinds. The still of a Live Photo is «фото из Live Photo». |
| File, files | файл, файла, файлов | Files on disk are counted as files: a folder of 48 189 files gives 35 218 снимков. A format, a copy that did not finish, a file name: файл, not снимок. |
| Import (noun); Import (button) | Импорт; Импортировать | |
| Import from iPhone | Импорт с iPhone | |
| Import from folder | Импорт из папки | |
| Import history | История импорта | |
| Copy into the library | Скопировать в медиатеку | |
| Duplicates; exact duplicate | Дубликаты; точная копия | |
| Keep (a copy) | Оставить | |
| Trash | Корзина | Pearl's Trash; lower case inside a sentence («в корзину»). Windows' one is «корзина Windows». |
| Move to trash | Переместить в корзину | Short form on buttons: «В корзину». |
| Restore; Restore all | Восстановить; Восстановить все | |
| Empty trash | Очистить корзину | |
| Library health | Состояние медиатеки | |
| Check, checking | Проверка, проверить | Statuses: «Проверка…». |
| Missing (files) | Не найдены; пропавшие файлы | |
| Live Photo | Live Photo | Apple's term, not translated. |
| Motion (of a Live Photo) | движение | «Видео» where the movie file itself is meant (Duplicates). |
| Thumbnail; preview | Миниатюра; превью | |
| Catalog | Каталог | Pearl's database: albums, favorites, Trash. |
| Backup; Back up now | Резервная копия; Создать копию | |
| Settings | Настройки | |
| General, Library, Import, Privacy, Backups, Advanced | Общие, Медиатека, Импорт, Конфиденциальность, Резервные копии, Дополнительно | Settings sections. |
| Theme: Light, Dark, Match Windows | Тема: Светлая, Тёмная, Как в Windows | |
| Viewer; quick viewer | Просмотр; быстрый просмотр | |
| Details (info panel) | Сведения | |
| Show in Explorer | Показать в Проводнике | |
| Open with | Открыть с помощью | |
| Select, Selected, Select all | Выбрать, Выбрано, Выбрать все | |
| Cancel, Close, OK, Done | Отмена, Закрыть, ОК, Готово | |
| Saved | Сохранено | |
| Folder; library folder | Папка; папка медиатеки | |
| Storage | Место на диске | |
| Diagnostics | Диагностика | |
| Device | Устройство | |
| Unlock your iPhone; Trust | Разблокируйте iPhone; «Доверять» | As the iPhone itself says in Russian. |
| Screenshot | Снимок экрана | |
| B, KB, MB, GB, TB; s, min, h | Б, КБ, МБ, ГБ, ТБ; с, мин, ч | As Explorer writes them. |

## Russian style

- Address the person as «вы», lower case. Short and calm, as in Explorer, Windows Photos and Lightroom in Russian.
- Buttons and menu commands: infinitive («Импортировать», «Восстановить», «Показать в Проводнике»).
- A process under way: a noun with an ellipsis («Копирование…», «Проверка iPhone…»).
- ё is written (Тёмная, удалённые). Quotes «ёлочки». Dash — with spaces.
- Brand and technical names stay as they are: iPhone, Windows, Live Photo, HEIC, JPEG, USB. Explorer is «Проводник».
- An anglicism where Russian sounds forced (превью, Live Photo); a Russian word where it is natural (миниатюра, папка).
- Russian is about a quarter longer: buttons, segments, badges and titles must not cut it (wrap or trim where needed).
