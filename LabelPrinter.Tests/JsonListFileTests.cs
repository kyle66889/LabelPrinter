using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class JsonListFileTests
{
    public sealed record Item(string Id, string V) : IJsonListItem;

    private static string NewPath() =>
        Path.Combine(Path.GetTempPath(), "LabelPrinterTests", Guid.NewGuid().ToString("N"), "list.json");

    [Fact]
    public void Adds_and_removes_append_to_the_journal_instead_of_rewriting_the_list()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);

        file.Add(new Item("a", "1"));
        file.Add(new Item("b", "2"));
        file.RemoveAll(i => i.Id == "a");

        Assert.False(File.Exists(path));                       // no full rewrite yet
        Assert.Equal(1 + 3, File.ReadAllLines(path + ".journal").Length);   // header + one line per change
        JsonListFile<Item>.DropCache(path);
        Assert.Equal(new[] { "b" }, new JsonListFile<Item>(path).Load().Select(i => i.Id));
    }

    [Fact]
    public void Emptying_the_list_folds_the_journal_into_an_empty_snapshot()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);

        file.Add(new Item("a", "1"));
        file.RemoveAll(_ => true);

        Assert.False(File.Exists(path + ".journal"));
        Assert.Equal("[]", File.ReadAllText(path).Trim());
    }

    [Fact]
    public void A_long_journal_is_compacted_into_the_snapshot()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);

        var n = JsonListFile<Item>.MinJournalBeforeCompact + 50;
        for (var i = 0; i < n; i++)
            file.Add(new Item(i.ToString(), "x"));
        Assert.Equal(1 + n, File.ReadAllLines(path + ".journal").Length);   // adds only: journal no longer than the list

        file.RemoveAll(i => i.Id == "0");                                 // journal would now outgrow the list

        Assert.False(File.Exists(path + ".journal"));
        JsonListFile<Item>.DropCache(path);
        Assert.Equal(n - 1, new JsonListFile<Item>(path).Load().Count);
    }

    [Fact]
    public void After_a_crash_a_half_written_journal_line_is_skipped()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);
        file.Add(new Item("a", "1"));
        file.Add(new Item("b", "2"));
        File.AppendAllText(path + ".journal", "{\"Add\":{\"Id\":\"e");

        JsonListFile<Item>.DropCache(path);

        Assert.Equal(new[] { "a", "b" }, new JsonListFile<Item>(path).Load().Select(i => i.Id));
    }

    // The queue drains: the last remove folds everything into an empty snapshot. If the old
    // journal survives (power cut, or antivirus holding it when it is deleted), the printed job
    // must not come back from it.
    [Fact]
    public void A_journal_left_behind_by_compaction_never_brings_a_finished_job_back()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);
        file.Add(new Item("a", "1"));
        var journalBeforeDrain = File.ReadAllText(path + ".journal");   // {"Add": a}

        file.RemoveAll(i => i.Id == "a");
        Assert.False(File.Exists(path + ".journal"));
        File.WriteAllText(path + ".journal", journalBeforeDrain);       // as if the delete never happened

        JsonListFile<Item>.DropCache(path);
        Assert.Empty(new JsonListFile<Item>(path).Load());

        // The next change starts a fresh journal over the stale one.
        var after = new JsonListFile<Item>(path);
        after.Add(new Item("b", "2"));
        JsonListFile<Item>.DropCache(path);
        Assert.Equal(new[] { "b" }, new JsonListFile<Item>(path).Load().Select(i => i.Id));
    }

    [Fact]
    public void A_journal_left_behind_by_size_compaction_is_ignored_too()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);
        var n = JsonListFile<Item>.MinJournalBeforeCompact + 1;
        for (var i = 0; i < n; i++)
            file.Add(new Item(i.ToString(), "x"));
        var journalBeforeCompaction = File.ReadAllText(path + ".journal");

        file.RemoveAll(i => i.Id == "0");                                 // compacts
        File.WriteAllText(path + ".journal", journalBeforeCompaction);

        JsonListFile<Item>.DropCache(path);
        var items = new JsonListFile<Item>(path).Load();
        Assert.Equal(n - 1, items.Count);
        Assert.DoesNotContain(items, i => i.Id == "0");
    }

    [Fact]
    public void A_change_that_could_not_be_written_is_saved_with_the_next_one()
    {
        var path = NewPath();
        var errors = new List<string>();
        var file = new JsonListFile<Item>(path, errors.Add);
        file.Add(new Item("a", "1"));
        file.Add(new Item("b", "2"));

        // Both the journal and the snapshot's temp file are held open by another program.
        using (new FileStream(path + ".journal", FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            file.Add(new Item("c", "3"));
        Assert.NotEmpty(errors);

        file.Add(new Item("d", "4"));                                     // files free again

        JsonListFile<Item>.DropCache(path);
        Assert.Equal(new[] { "a", "b", "c", "d" }, new JsonListFile<Item>(path).Load().Select(i => i.Id));
    }

    [Fact]
    public void Removing_many_items_at_once_saves_them_together()
    {
        var path = NewPath();
        var file = new JsonListFile<Item>(path);
        for (var i = 0; i < 5; i++)
            file.Add(new Item(i.ToString(), "x"));

        file.RemoveAll(i => i.Id != "4");

        Assert.Equal(1 + 5 + 4, File.ReadAllLines(path + ".journal").Length);
        file.RemoveAll(_ => true);
        Assert.False(File.Exists(path + ".journal"));
        JsonListFile<Item>.DropCache(path);
        Assert.Empty(new JsonListFile<Item>(path).Load());
    }

    [Fact]
    public void Reads_the_old_indented_array_format_and_notices_outside_changes()
    {
        var path = NewPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "[\n  {\n    \"Id\": \"a\",\n    \"V\": \"1\"\n  }\n]");
        var file = new JsonListFile<Item>(path);
        Assert.Equal("a", Assert.Single(file.Load()).Id);

        File.WriteAllText(path, """[{"Id":"a","V":"1"},{"Id":"z","V":"26"}]""");

        Assert.Equal(new[] { "a", "z" }, file.Load().Select(i => i.Id));
        Assert.True(file.Contains("z"));
    }

    [Fact]
    public void Adding_an_id_twice_keeps_one()
    {
        var file = new JsonListFile<Item>(NewPath());

        file.Add(new Item("a", "1"));
        file.Add(new Item("a", "1"));

        Assert.Single(file.Load());
    }
}
