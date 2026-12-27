# Tsugi: product notes

## Who and what it's for

One owner, on their Windows laptop, browsing and collecting anime art from Danbooru, Gelbooru, Zerochan and yande.re. It replaces Grabber for browsing and downloading on the PC. Boorusama stays on the phone. PC only, ever.

## Purpose

- One search across every site, blended into one feed.
- Saved tags and categories, viewed together, filtered and sorted any way.
- Originals downloaded under the sites' own names, never twice.

## Decisions for this app

| Topic | Decision |
| --- | --- |
| Stack | C# WPF on .NET 8, reusing Kestrel's (and so Ginkgo's) shell, theme, Appearance, grid layouts, viewer stage and video engine. |
| Layout | A rail (Browse, Queues, Import; Look, Settings, Keys, Log). Browse has a resizable saved-tags list (B hides it) beside the blended view. |
| Duplicates | The same picture on several sites (same MD5) is one tile, with a badge per site. Its best copy (largest file) is downloaded. |
| Saved tags | Kept as a local index of post info (SQLite), not images. Tags with more than 20,000 posts on one site are searched live (adjustable). |
| First index | Posts found when a tag is first indexed don't count as new; only posts added after that do. |
| Seen | A post is seen once it's scrolled past (or opened in the viewer). |
| New posts check | Runs when Tsugi opens; a toast says how many are new across how many tags. |
| Sorting across sites | Score and favourites rank each post within its own site. Posts with no value for the first sort are left out, with a note at the top saying how many and from which sites. |
| Zerochan dates | Zerochan's API has no dates, so they're estimated from post numbers (a table read from Zerochan in December 2026), shown with "≈". |
| Ratings | Zerochan has none: its posts are "Unrated", a tickable rating filter of its own. |
| File names | Each site's own Save As name (README, File names). Danbooru ugoira download as the converted video. |
| Queues | Each queue has its own folder (default `Downloads\<queue>`). 3 files at a time, at most 2 per site. Items you already have are skipped and say why. |
| Already have | Folders the owner adds are scanned. Names are read first (MD5 in Danbooru/Gelbooru names, post numbers in Zerochan/yande.re names); other files are hashed once. |
| Import | Danbooru saved searches, Firefox bookmarks (HTML or JSON) and Boorusama backups go into a review list with a similar-search finder, before anything is saved. Labels and bookmark folders become categories (optional). |
| Backup | Includes the accounts' favourites (with post info) and saved searches, so losing an account loses nothing. |
| Sign-ins | Stored encrypted with DPAPI (this Windows user only). Gelbooru requires its API key; Zerochan requires the user name in the user agent. yande.re is browsed signed out. |
| Politeness | Each site has its own pace (about one request per 0.6–1.3 s) and backs off when asked (429). |

## Differences from the shared standards

| Standard | What Tsugi does, and why |
| --- | --- |
| Videos: hover previews in the grid | Not in 1.0. Booru previews are still images, and playing a tile means downloading the video first. Planned for later. |
| GIFs animate in the grid | GIFs animate in the viewer. Grid tiles show the site's still preview, for the same reason. |
| Move log / undo | Tsugi doesn't move or rename your files, so there's nothing to undo. Downloads never overwrite. |

## Never in it

- Writing to the sites beyond favourites. No uploads, no tag edits, no comments.
- Deleting files on disk. Downloads are only ever added.

## Coming next (1.1)

- Favourites sync: every downloaded post favourited slowly in the background, on every site with an account.
- Favourites screens for each site.
