using System.Text.Json;
using Tsugi.Core;
using Tsugi.Data;
using Tsugi.Data.Boorus;

// Plain checks, run by the build before anything is published. No test framework: a failure prints and the exit code is 1.
int pass = 0, fail = 0;
void Check(bool ok, string name) { if (ok) pass++; else { fail++; Console.WriteLine("FAIL: " + name); } }
string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

// ---- reading each site's real answers ----
Post dan;
{
    using var doc = JsonDocument.Parse(Fixture("danbooru-posts.json"));
    dan = DanbooruClient.Parse(doc.RootElement[0])!;
    Check(dan is not null && dan.Site == Site.Danbooru && dan.Md5 == "88893e8e9bc0f36a273475f867ae57b6", "Danbooru post read");
    Check(dan!.Rating == Rating.General && dan.Width > 0 && dan.FileSize > 0 && dan.CreatedUtc.Year > 2000, "Danbooru rating, size, date");
    Check(dan.Characters.Contains("agatsuma_zenitsu") && dan.Artists.Contains("salmon88") && dan.Copyrights.Contains("kimetsu_no_yaiba"), "Danbooru tag groups");
    Check(FileNames.WebName(dan) == "__agatsuma_zenitsu_kimetsu_no_yaiba_drawn_by_salmon88__88893e8e9bc0f36a273475f867ae57b6.jpg", "Danbooru Save As name: " + FileNames.WebName(dan));
}
{
    using var doc = JsonDocument.Parse(Fixture("yandere-posts.json"));
    var kinds = doc.RootElement.GetProperty("tags").EnumerateObject().ToDictionary(k => k.Name, k => YandereClient.KindOf(k.Value.GetString()!));
    var y = YandereClient.Parse(doc.RootElement.GetProperty("posts")[0], kinds)!;
    Check(y.Site == Site.Yandere && y.Md5.Length == 32 && y.FileSize > 0 && y.Rating == Rating.General, "yande.re post read (s = General)");
    Check(FileNames.WebName(y).StartsWith($"yande.re {y.Id} ") && !FileNames.WebName(y).Contains('%'), "yande.re Save As name: " + FileNames.WebName(y));
    Check(y.Copyrights.Contains("touhou"), "yande.re tag types from api_version 2");
}
{
    using var doc = Net.ParseLenient(Fixture("zerochan-list.txt"));
    var items = doc.RootElement.GetProperty("items");
    var z = ZerochanClient.Parse(items[0]);
    Check(items.GetArrayLength() == 2 && z.Id == 4513847 && z.Md5.Length == 32, "Zerochan list read through the junk around it");
    Check(z.PreviewUrl.EndsWith(".600.4513847.jpg") && z.PreviewUrl.Contains("Karellen."), "Zerochan 600 px JPEG thumbnail: " + z.PreviewUrl);
    Check(z.DateIsEstimate && z.CreatedUtc.Year is >= 2024 and <= 2026, "Zerochan date estimated: " + z.CreatedUtc);
    using var one = Net.ParseLenient(Fixture("zerochan-post.json"));
    var p = new Post { Site = Site.Zerochan, Id = 4597509, PrimaryTag = "Xenogears" };
    p.FileUrl = one.RootElement.Str("full"); p.Ext = Post.ExtOf(p.FileUrl);
    Check(FileNames.WebName(p) == "Xenogears.full.4597509.jpg", "Zerochan Save As name: " + FileNames.WebName(p));
}
{
    var g = new Post { Site = Site.Gelbooru, Id = 1, Md5 = "8fcf210ae8f1a88e988b10054ebacd52", Ext = "jpg", FileUrl = "https://img3.gelbooru.com/images/8f/cf/8fcf210ae8f1a88e988b10054ebacd52.jpg" };
    Check(FileNames.WebName(g) == "8fcf210ae8f1a88e988b10054ebacd52.jpg", "Gelbooru Save As name");
    Check(GelbooruClient.ParseDate("Sat Dec 21 10:02:17 -0600 2024") == new DateTime(2024, 12, 21, 16, 2, 17, DateTimeKind.Utc), "Gelbooru dates");
    var ug = new Post { Site = Site.Danbooru, Md5 = "f24f1b99c8869471536ab8d512f4cb0c", Ext = "zip", VideoUrl = "https://cdn.donmai.us/sample/f2/4f/sample-f24f1b99c8869471536ab8d512f4cb0c.webm", Artists = new[] { "x" } };
    Check(ug.DownloadExt == "webm" && ug.Kind == MediaKind.Video && FileNames.WebName(ug).EndsWith("__f24f1b99c8869471536ab8d512f4cb0c.webm"), "ugoira downloads as the converted video");
    Check(FileNames.Safe("yande.re 1 gochuumon_wa_usagi_desu_ka?.jpg") == "yande.re 1 gochuumon_wa_usagi_desu_ka_.jpg", "names Windows can't take");
    Check(FileNames.Md5FromName("__a__88893e8e9bc0f36a273475f867ae57b6.jpg") == "88893e8e9bc0f36a273475f867ae57b6", "MD5 from a saved name");
    Check(FileNames.PostFromName("Xenogears.full.4597509.jpg") == (Site.Zerochan, 4597509L) && FileNames.PostFromName("yande.re 324182 a b.jpg") == (Site.Yandere, 324182L), "post from a saved name");
    var taken = new HashSet<string> { Path.Combine("d", "a.jpg"), Path.Combine("d", "a (2).jpg") };
    Check(FileNames.Free("d", "a.jpg", taken.Contains) == Path.Combine("d", "a (3).jpg"), "never overwrites: (2), (3)…");
    Check(FileNames.DanbooruName("m", new[] { "a", "b", "c", "d", "e", "f" }, Array.Empty<string>(), Array.Empty<string>(), "png") == "__a_b_c_d_e_and_1_more__m.png", "Danbooru name with many characters");
    Check(FileNames.DanbooruName("6aa71f8058898d0a45f021ac8bebd4d4", new[] { "duncan_(azur_lane)", "duncan_(bunny_spy_on_the_trail_of_secrets)_(azur_lane)" }, new[] { "azur_lane" }, new[] { "salmon88" }, "jpg")
          == "__duncan_azur_lane_drawn_by_salmon88__6aa71f8058898d0a45f021ac8bebd4d4.jpg", "Danbooru name matches the website (post 12848585)");
    Check(FileNames.DanbooruName("m", new[] { "a_(x)" }, new[] { "p", "q", "r" }, new[] { "z" }, "jpg") == "__a_p_and_2_more_drawn_by_z__m.jpg", "Danbooru name: one copyright and N more");
}

// ---- tags ----
{
    Check(TagText.Canonical("Hatsune Miku") == "hatsune_miku" && TagText.Canonical(" hatsune__miku ") == "hatsune_miku", "canonical tags");
    Check(TagText.ToTitle("kimetsu_no_yaiba") == "Kimetsu no Yaiba" && TagText.ToTitle("ouka_(maomusci)") == "Ouka (Maomusci)", "Title Case for Zerochan: " + TagText.ToTitle("ouka_(maomusci)"));
    Check(TagText.ToTitle("Ouka (maomusci)") == "Ouka (maomusci)", "hand-written Title Case kept");
    Check(TagMatcher.Bare("shikina_(mochigushi_)") == "shikina", "bare artist name");
}

// ---- searches, bookmarks and imports ----
{
    var s = SearchText.Parse("rororo order:favcount rating:g,s score:>10 -comic", Site.Danbooru);
    Check(s.Tags.SequenceEqual(new[] { "rororo", "-comic" }), "tags kept: " + string.Join(" ", s.Tags));
    Check(s.Sort.Count == 1 && s.Sort[0] == new SortLevel(SortKey.Favourites, true), "order:favcount → favourites ↓");
    Check(s.Filters.Ratings.SetEquals(new[] { Rating.General, Rating.Sensitive }) && s.Filters.MinScore == 11, "rating and score filters");
    var id = SearchText.Parse("x order:id", Site.Danbooru);
    Check(id.Sort[0] == new SortLevel(SortKey.Posted, false), "order:id is oldest first");

    var b = SearchText.FromUrl("https://danbooru.donmai.us/posts?tags=renoahh+order%3Ascore&z=5");
    Check(b is not null && b.Site == Site.Danbooru && b.Tags.SequenceEqual(new[] { "renoahh" }) && b.Sort[0].Key == SortKey.Score, "Danbooru bookmark with a sort");
    var pg = SearchText.FromUrl("https://danbooru.donmai.us/posts?page=2&tags=shiwudesu+");
    Check(pg!.Page == 2 && pg.Tags.SequenceEqual(new[] { "shiwudesu" }), "page number read (and dropped later)");
    var gb = SearchText.FromUrl("https://gelbooru.com/index.php?page=post&s=list&tags=wang-xi&pid=42");
    Check(gb!.Site == Site.Gelbooru && gb.Tags[0] == "wang-xi" && gb.Page == 2, "Gelbooru bookmark");
    var zc = SearchText.FromUrl("https://www.zerochan.net/Ouka+%28maomusci%29");
    Check(zc!.Site == Site.Zerochan && zc.Tags[0] == "Ouka (maomusci)", "Zerochan bookmark: " + zc.Tags.FirstOrDefault());
    Check(SearchText.FromUrl("https://www.zerochan.net/nmgmkn?s=fav")!.Sort[0].Key == SortKey.Favourites, "Zerochan popular sort");
    Check(SearchText.FromUrl("https://yande.re/post?tags=luna_lia")!.Site == Site.Yandere, "yande.re bookmark");
    Check(SearchText.FromUrl("https://danbooru.donmai.us/posts/12345") is null, "a post isn't a search");

    string html = """
<DL><p>
<DT><H3>Booru Saved Artists</H3>
<DL><p>
<DT><A HREF="https://danbooru.donmai.us/posts?tags=neisbeis&z=1">Neisbeis | Danbooru</A>
<DT><A HREF="https://kagamihara.donmai.us/posts?tags=xe_%28execut3r%29&z=1">Xe | Danbooru</A>
<DT><A HREF="https://rule34.us/index.php?r=posts/index&q=albasnipple">Rule34</A>
<DT><A HREF="https://konachan.com/post?tags=miazi">/miazi</A>
<DT><A HREF="https://example.com/">Not a booru</A>
<DT><A HREF="https://danbooru.donmai.us/posts?tags=a%26b&amp;z=1">A and B</A>
</DL><p>
</DL><p>
""";
    var r = Importers.FirefoxHtml(html);
    Check(r.Searches.Count == 3 && r.Searches.All(x => x.Labels.Contains("Booru Saved Artists")), "Firefox HTML: searches with their folder: " + r.Searches.Count);
    Check(r.Searches[1].Tags[0] == "xe_(execut3r)" && r.Searches[1].Site == Site.Danbooru, "Danbooru mirror counts as Danbooru");
    Check(r.Skipped.Count == 2 && r.Skipped.All(x => x.why.Contains("isn't one of Tsugi's sites")), "other boorus skipped with a reason");
    Check(r.Searches[2].Tags[0] == "a&b", "HTML entities in links");

    using var bj = JsonDocument.Parse("""{"version":1,"exportVersion":"4.3.2","data":[{"name":"10_4_(10f0ur)","labels":null,"queryType":"null"},{"name":"a b","labels":["Fav"],"queryType":"null"}]}""");
    var bo = Importers.Boorusama(bj.RootElement);
    Check(bo.Searches.Count == 2 && bo.Searches[0].Tags[0] == "10_4_(10f0ur)" && bo.Searches[1].Tags.Count == 2 && bo.Searches[1].Labels[0] == "Fav", "Boorusama backup");
    {
        // Boorusama 4.7: a .zip of several files, favourite tags with a "tags" list, a site for site-only ones, and collections
        var zp = Path.Combine(Path.GetTempPath(), "tsugi-test-boorusama.zip");
        File.Delete(zp);
        using (var z = System.IO.Compression.ZipFile.Open(zp, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Put(string name, string text) { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
            Put("manifest.json", """{"version":1,"sourceFiles":{"favorite_tags":"boorusama_favorite_tags_x.json"}}""");
            Put("boorusama_favorite_tags_x.json", """{"version":3,"exportVersion":"4.7.0","data":[{"scope":"site","name":"incase","labels":[],"tags":["incase"],"siteUrl":"danbooru.donmai.us","booruTypeName":"danbooru","collections":["Artists"]},{"scope":"everywhere","name":"two tags","labels":["Fav"],"tags":["a_b","c"],"siteUrl":"","booruTypeName":"","collections":[]},{"scope":"site","name":"g","tags":["g_tag"],"siteUrl":"gelbooru.com","booruTypeName":"gelbooru","collections":[]}]}""");
            Put("boorusama_settings_x.json", "{}");
        }
        var bz = Importers.FromFile(zp);
        Check(bz.Searches.Count == 3 && bz.Searches[0].Tags[0] == "incase" && bz.Searches[0].Labels.Contains("Artists"), "Boorusama .zip backup: " + bz.Searches.Count);
        Check(bz.Searches[1].Tags.Count == 2 && bz.Searches[1].Labels[0] == "Fav" && bz.Searches[2].Site == Site.Gelbooru, "Boorusama .zip: tag lists, labels and sites");
        File.Delete(zp);
    }

    using var fj = JsonDocument.Parse("""{"type":"text/x-moz-place-container","title":"","children":[{"type":"text/x-moz-place-container","title":"Artists","children":[{"type":"text/x-moz-place","title":"x","uri":"https://danbooru.donmai.us/posts?tags=momi"}]}]}""");
    var ff = Importers.FirefoxJson(fj.RootElement);
    Check(ff.Searches.Count == 1 && ff.Searches[0].Labels[0] == "Artists", "Firefox JSON backup");
}

// ---- similar searches ----
{
    ImportedSearch I(Site s, string q, string src = "x") { var r = SearchText.Parse(q, s); r.Source = src; return r; }
    var list = new List<ImportedSearch>
    {
        I(Site.Danbooru, "krystopher_decker"), I(Site.Danbooru, "krystopher_decker"),              // the same
        I(Site.Danbooru, "rororo"), I(Site.Danbooru, "rororo order:favcount"),                     // + sort
        I(Site.Danbooru, "gongzuotianxiadiyi"), I(Site.Danbooru, "gongzuotianxiadiyi fire_emblem"),  // contains
        I(Site.Zerochan, "Ouka (maomusci)"), I(Site.Danbooru, "ouka_(maomusci)"),                  // spelling
        I(Site.Danbooru, "salmon88"), I(Site.Zerochan, "Salmon88V"),                              // another name
        I(Site.Danbooru, "unrelated"),
    };
    var groups = Similar.Find(list, x => x.CanonicalTags(), x => x.ExtrasText(), t => t == "salmon88v" ? "salmon88" : t);
    Check(groups.Count == 5, "five groups of similar searches: " + groups.Count);
    Check(groups.Any(g => g.Links.Any(l => l.why == SimilarWhy.SameTagsExtras)), "same tags with a sort found");
    Check(groups.Any(g => g.Links.Any(l => l.why == SimilarWhy.Contains)), "containment found");
    Check(groups.Any(g => g.Links.Any(l => l.why == SimilarWhy.SameArtist)), "artist's other name found");
    Check(groups.Any(g => g.Members.Any(m => m.Site == Site.Zerochan && m.Tags[0] == "Ouka (maomusci)") && g.Links.Any(l => l.why == SimilarWhy.SameTags)), "Zerochan spelling matches Danbooru's");
    Check(!groups.Any(g => g.Members.Any(m => m.Tags.FirstOrDefault() == "unrelated")), "unrelated left alone");
}

// ---- blending, ranking, filters and sorts ----
{
    var now = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
    Post P(Site s, long id, string md5, int? score, int days, long size = 1000, int w = 1000, int h = 1500, Rating r = Rating.General, string ext = "jpg")
        => new() { Site = s, Id = id, Md5 = md5, Score = score, CreatedUtc = now.AddDays(-days), FileSize = size, Width = w, Height = h, Rating = r, Ext = ext, Tags = new[] { "t" } };
    string M(int i) => i.ToString("x32");
    var posts = new List<Post>
    {
        P(Site.Danbooru, 1, M(1), 500, 1, 2000), P(Site.Gelbooru, 9, M(1), 20, 1, 0),           // same picture on two sites
        P(Site.Danbooru, 2, M(2), 100, 10), P(Site.Danbooru, 3, M(3), 50, 20),
        P(Site.Yandere, 4, M(4), 30, 5), P(Site.Yandere, 5, M(5), 5, 40, r: Rating.Explicit),
        P(Site.Zerochan, 6, M(6), null, 3, r: Rating.Unknown), P(Site.Danbooru, 7, M(7), 10, 400, ext: "mp4"),
    };
    var entries = Blend.Merge(posts);
    Check(entries.Count == 7 && entries[0].Copies.Count == 2 && entries[0].Best.Site == Site.Danbooru, "same picture merged; best copy is the biggest");

    var byNew = Blend.Apply(entries, new FilterSet(), new[] { new SortLevel(SortKey.Posted, true) }, now: now);
    Check(byNew.Entries[0].Best.Id == 1 && byNew.Entries[1].Best.Id == 6 && byNew.Entries[^1].Best.Id == 7, "newest first, sites mixed together");

    var byScore = Blend.Apply(entries, new FilterSet(), new[] { new SortLevel(SortKey.Score, true) }, now: now);
    {
        // last favourited: each site's own order (0 first); tiles without a place go last
        var order = entries.Select((e, i) => (e.Key, i)).ToDictionary(x => x.Key, x => (long)(entries.Count - 1 - x.i));
        var byFav = Blend.Apply(entries, new FilterSet(), new[] { new SortLevel(SortKey.Favourited, true) }, now: now, favOrder: e => order.TryGetValue(e.Key, out var o) ? o : null);
        Check(byFav.Entries.First().Key == entries.Last().Key, "last favourited first");
    }
    Check(byScore.LeftOut.GetValueOrDefault(Site.Zerochan) == 1 && byScore.Entries.All(e => e.Best.Site != Site.Zerochan), "posts with no score left out of a score sort");
    Check(byScore.LeftOutNote(SortKey.Score)!.Contains("1 post has no score") && byScore.LeftOutNote(SortKey.Score)!.Contains("Zerochan"), "the note says what was left out: " + byScore.LeftOutNote(SortKey.Score));
    // yande.re's best (score 30) ranks at the top of its site, level with Danbooru's best (500), above Danbooru's 100
    int iY = byScore.Entries.FindIndex(e => e.Best.Id == 4), iD2 = byScore.Entries.FindIndex(e => e.Best.Id == 2);
    Check(iY < iD2, "scores ranked within each site, so yande.re isn't buried under Danbooru");

    var f = new FilterSet { Ratings = { Rating.General }, Kinds = { MediaKind.Image }, WithinDays = 30 };
    var filtered = Blend.Apply(entries, f, new[] { new SortLevel(SortKey.Posted, true) }, now: now);
    Check(filtered.Entries.All(e => e.Rating == Rating.General && e.Best.Kind == MediaKind.Image && e.Created >= now.AddDays(-30)), "rating, type and date filters");
    Check(!filtered.Entries.Any(e => e.Best.Site == Site.Zerochan), "Zerochan (unrated) left out of a rating filter unless Unrated is ticked");
    var several = Blend.Apply(entries, new FilterSet { OnSeveralSites = Tri.Yes }, new[] { new SortLevel(SortKey.Posted, true) }, now: now);
    Check(several.Entries.Count == 1 && several.Entries[0].Copies.Count == 2, "on several sites");
    var stacked = Blend.Apply(entries, new FilterSet(), new[] { new SortLevel(SortKey.Site, false), new SortLevel(SortKey.Posted, false) }, now: now);
    Check(stacked.Entries[0].Best.Site == Site.Danbooru && stacked.Entries[0].Best.Id == 7, "stacked sorts: site, then oldest");
    var deleted = P(Site.Danbooru, 99, M(99), 1, 1); deleted.IsDeleted = true;
    var withDel = Blend.Merge(posts.Append(deleted));
    Check(Blend.Apply(withDel, new FilterSet(), new[] { new SortLevel(SortKey.Posted, true) }, now: now).Entries.Count == 7, "deleted posts hidden by default");
    Check(Blend.Apply(withDel, new FilterSet { ShowDeleted = true }, new[] { new SortLevel(SortKey.Posted, true) }, now: now).Entries.Count == 8, "Show deleted");
    Check(new FilterSet { Ratings = { Rating.Explicit }, MinWidth = 100 }.Describe().Count == 2, "filter pills");
}

// ---- Zerochan dates ----
{
    var d = ZerochanDates.Estimate(4597509);
    Check(d > new DateTime(2025, 10, 1) && d < new DateTime(2025, 11, 1), "Zerochan 4597509 ≈ Oct 2025: " + d.ToString("d MMM yyyy"));
}

// ---- the database ----
{
    string dir = Path.Combine(Path.GetTempPath(), "tsugi-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    using (var db = new Db(Path.Combine(dir, "t.db")))
    {
        var s = new SavedSearch { Name = "salmon88", Queries = { [Site.Danbooru] = new() { "salmon88" }, [Site.Zerochan] = new() { "Salmon88" } }, Off = { Site.Zerochan } };
        long id = db.SaveSearch(s);
        Check(id > 0 && db.Searches().Single().Off.Contains(Site.Zerochan), "saved tag kept with its switched-off sites");
        Check(s.ActiveSites.SequenceEqual(new[] { Site.Danbooru }), "switched-off sites aren't searched");
        int added = db.AddToSearch(id, new[] { dan });
        Check(added == 1 && db.AddToSearch(id, new[] { dan }) == 0, "posts indexed once");
        var (posts, from, _) = db.LoadSearches(new[] { id });
        Check(posts.Count == 1 && posts[0].Md5 == dan.Md5 && from[dan.Key].Contains(id), "index loads back");
        var (again, _, _) = db.LoadSearches(new[] { id });
        Check(ReferenceEquals(again[0], posts[0]), "reading the index again reuses posts already in memory");
        Check(posts[0].Tags.Length == 0 || ReferenceEquals(posts[0].Tags[0], SharedStringsConverter.Share(posts[0].Tags[0])), "tags are shared strings");
        db.AddToSearch(id, new[] { dan });
        db.SavePosts(new[] { dan });
        var (changed, _, _) = db.LoadSearches(new[] { id });
        Check(changed.Count == 1 && changed[0].Md5 == dan.Md5, "a changed post is read again");
        Check(db.NewCounts()[id] == 1, "new posts counted");
        db.MarkSeen(new[] { Blend.MatchKey(dan) });
        Check(!db.NewCounts().ContainsKey(id), "seen once scrolled past");
        long q = db.AddQueue("Test", "");
        Check(db.AddToQueue(q, new[] { dan }) == 1 && db.AddToQueue(q, new[] { dan }) == 0, "queue skips posts already in it");
        Check(db.Queues().Single().Count == 1, "queue count");
        long pq = db.QueueNamed("My Pool");
        Check(db.QueueNamed("my pool") == pq, "a queue found by its name");
        var dan2 = new Post { Site = Site.Gelbooru, Id = 77, Md5 = new string((char)0x61, 32), FileUrl = "https://example.invalid/a.jpg" };
        db.AddToQueue(pq, new[] { dan, dan2 }, numbered: true);
        var nq = db.NextQueued(pq, 10);
        Check(nq.Count == 2 && nq[0].Seq == 1 && nq[1].Seq == 2 && nq[0].SeqWidth == 3, "a set queued in order is numbered");
        db.SaveOwned(new[] { ("E:\\a\\x.jpg", 1L, 1L, dan.Md5, (Site?)null, 0L) });
        Check(db.Owned().byMd5.ContainsKey(dan.Md5), "files you already have");
    }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(dir, true); } catch { }
}

// ---- secrets ----
{
    Check(Secrets.Unprotect(Secrets.Protect("abc")) == "abc" && Secrets.Protect("") == "", "secrets round trip");
}

Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
