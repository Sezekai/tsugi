# Tsugi

A Windows app for browsing boorus. Danbooru, Gelbooru, Zerochan and yande.re results come back blended into one feed. You can save searches as tags, view whole categories of them together, filter and sort any way you like, and download originals one at a time or through named queues.

## Install and update

1. Download `Tsugi-vX.Y.Z-windows.zip` from [Releases](https://github.com/Sezekai/tsugi/releases).
2. Unzip it into `E:\Pictures`, so the program is `E:\Pictures\Tsugi\App\Tsugi.exe`.
3. Start `App\Tsugi.exe`.

To update, press **Update** in the title bar or in Settings → About. Tsugi downloads the new version, checks it and restarts into it. Tether can update it from the phone too.

## Where things live

| What | Where |
| --- | --- |
| The program | `E:\Pictures\Tsugi\App\` |
| Settings, sign-ins (encrypted with Windows' own protection), database (index, saved tags, queues), logs | `%LOCALAPPDATA%\Tsugi` |
| Thumbnails and the viewer's cache | `E:\Pictures\Tsugi\Cache` |
| Downloads | `E:\Pictures\Tsugi\Downloads\<queue>` (each queue's folder can be changed) |
| Backups | `E:\Pictures\Tsugi\Backups` |

Settings → Storage lists each place with its size, and can open, move or clear it.

## Features

- **Blended search:** one search box queries every switched-on site. Results are mixed together newest first, not one site after another.
- **Site strip:** each site's tag(s), with post counts. A site finding nothing shows in amber. Click a site to correct its tag with that site's own suggestions, add alternatives (searched as "any of"), or turn it off for this search. Tsugi matches each site automatically first, using:
  - Danbooru's aliases;
  - the artist's other names;
  - Zerochan's Title Case.
- **Saved tags:** a saved tag keeps the name, each site's tags, the sites turned off, and the filters, sort and view.
- **Local index:** each saved tag keeps every post's info on your PC, so filters and sorts are instant.
  - The first index happens in the background with full progress. Posts found then don't count as new.
  - When Tsugi opens, it checks every saved tag for new posts and says how many there are.
  - A full refresh runs weekly. Tags with more than 20,000 posts on one site are searched live instead.
- **Categories:** a tag can be in as many as you like. Click a category to see all its tags blended together, or Ctrl+click several saved tags.
- **New and seen:** a post counts as seen once you scroll past it. Saved tags and categories show how many are new, and **Mark all seen** clears that count.
- **Filters**, each with its opposite, combinable:
  - rating, type, file type, shape;
  - width, height, megapixels, file size;
  - posted between dates, within the last week, month, 3 months, 6 months or year, older than;
  - score, favourites;
  - only or not certain sites, on several sites;
  - must have or must not have tags;
  - downloaded, already on your PC, favourited, in a queue, seen;
  - source link, parent/child set, uploader, deleted.
  
  Presets save filter-and-sort sets.
- **Sorts** can be stacked:
  - newest or oldest;
  - score, favourites;
  - file size, width, height, megapixels, shape;
  - site, saved tag, recently added, random.
  
  Score and favourites rank each post against the other posts from its own site, so one site's bigger numbers don't bury the others. Posts with no value for the chosen sort (Zerochan has no scores) are left out, and a line at the top says how many and from which sites.
- **Views:** Masonry, Grid and List (every column sorts). A thumbnail size slider and Ctrl + wheel resize the tiles. Tiles show:
  - site badges;
  - video and GIF labels;
  - downloaded, favourited, queued and "you have it" marks;
  - a line on new posts.
- **Hover card:** like Danbooru's. Shows a bigger preview, the tags by kind, and each site's size, rating, score and date.
- **The same picture on several sites** shows once, with a badge for each site (matched by MD5). The viewer switches between each site's copy, and downloads take the best one.
- **Viewer:** shows the sample first, then the original. The side panel (hidden with H) shows:
  - tags by kind: click to search, Ctrl+click to add to the search, right-click for more;
  - information, and the name the file will be saved as;
  - the artist's other names and links (from Danbooru);
  - comments;
  - notes over the picture (N);
  - pools and parent/child sets, as a strip under the picture.
  
  Videos and GIFs play, and Danbooru ugoira play as their converted video.
- **Downloads:**
  - **Save As:** the dialog opens with the site's own Save As name filled in.
  - **Queues:** add one picture, the ticked ones, the page, or every result (including ones not loaded yet). The picker lists pinned queues first, then the rest newest first, with counts and a search.
  - **Queues screen:** download any queue (or several) when you like, then retry, remove finished items or delete the queue. Shows the full progress: bar, %, bytes, speed, elapsed, time left, and each item's state.
  - Files are never overwritten: a taken name gets " (2)".
  - Pictures you already have are skipped, with which file and why.
- **File names** match each site's own Save As:

  | Site | Name |
  | --- | --- |
  | Danbooru | `__characters_copyright_drawn_by_artist__<md5>.jpg` |
  | Gelbooru | `<md5>.jpg` |
  | Zerochan | `Tag.full.<id>.jpg` |
  | yande.re | `yande.re <id> <tags>.jpg` |

  Danbooru ugoira download as the converted video.
- **Pictures you already have:** add folders such as `E:\Pictures\IMGs`.
  - Site file names are recognised without reading the file. Other files are read once for their MD5.
  - New files are found each time Tsugi opens.
- **Import:**
  - your Danbooru saved searches (their labels become categories);
  - Firefox bookmarks (an HTML export, even of one folder, or a JSON backup; folders become categories);
  - Boorusama backups.
  
  Everything goes into a review list first. Untick or delete what you don't want, edit, **Match other sites**, and **Find similar** (same tags written differently, with extra filters or a page number, one containing another, or the same artist under another name). For each similar group, keep one, merge, or keep all. The same finder works on your saved tags.
- **Favourites:** V favourites on Danbooru now. Syncing favourites on every site comes in 1.1.
- **Backup and export:** one file with saved tags, categories, presets, queues and download history, plus your accounts' favourites (post info) and saved searches. Made automatically (the last 10 are kept), with Back up now and Restore in Settings.

## Keys

| Key | Does |
| --- | --- |
| K | Keyboard shortcuts |
| / · Ctrl+F | Search box |
| F · F11 | Full screen |
| H | Hide the bars (in the viewer: its panel) |
| L | Log |
| M | Rail |
| B | Saved tags list |
| S | Settings |
| ← → ↑ ↓ · Home · End · PgUp · PgDn | Move around the grid; previous/next in the viewer |
| Enter · double-click | Open in the viewer |
| + − · Ctrl + wheel | Tile size (zoom in the viewer) |
| X · Ctrl+click · Shift+click · Ctrl+A | Tick |
| Q | Add to a queue |
| D | Download (Save As) |
| V | Favourite |
| N | Notes (viewer) |
| R | Random order |
| F5 | Check for new posts |
| Space | Play / pause a video |
| ↑ ↓ (viewer) | Zoom; volume for videos |
| 0 · 1 | Fit / actual size |
| Esc · mouse back | Close or go back, innermost first |

## Building and testing (for the developer)

GitHub Actions builds every push on `windows-latest`. It runs these steps, and publishes nothing if any of them fails:

1. Tests (`tests/Tsugi.Tests`: parsing each site's real answers, file names, blending, ranking, filters, imports, the similar finder, the database).
2. Publish (self-contained).
3. A self-test of the packaged app (`--selftest`: test data, every screen, pictures).
4. The update test.
5. Release as `vX.Y.Z`.

The self-test pictures are attached to the `selftest` pre-release.

Locally: `dotnet run --project tests/Tsugi.Tests`, and `dotnet build src/Tsugi.App -p:EnableWindowsTargeting=true`. Run from source, the app uses `dev-root` in the repo. `TSUGI_ROOT` and `TSUGI_DATA` override the folders.
