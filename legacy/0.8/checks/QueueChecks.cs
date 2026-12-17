using Grabber;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class QueueChecks
{
    [STAThread]
    static void Main()
    {
        // No real engine, profiles or history. Demo mode prevents Pump from launching a download.
        var dir = Path.Combine(Path.GetTempPath(), "GrabberChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var key in new[] { "GRAB_HOME", "GRAB_DATA", "GRAB_PROFILES", "GRAB_BIN" })
            Environment.SetEnvironmentVariable(key, dir);
        Environment.SetEnvironmentVariable("GRAB_DEMO", "queue");
        try { Run(dir); }
        finally { Directory.Delete(dir, true); }
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Run(string dir)
    {
        var file = Path.Combine(dir, "state.json");
        var saved = Store.Load();
        for (int i = 0; i < 26; i++)
            saved.Items.Add(new SavedItem { Id = i.ToString(), Title = $"Video {i}", State = (int)ItemState.Paused });
        Check(Store.Save(saved), "First save");
        var vm = new MainViewModel();
        Check(!vm.HasEnded && vm.CanResumeAll && vm.QueueSummary == "26 paused", "Only paused rows including older history");
        bool locked = false;
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            try { Store.Load(); } catch (IOException) { locked = true; }
        Check(locked && Store.Load().Items.Count == 26, "Lock leaves history intact");
        Check(Store.Save(saved) && File.Exists(file + ".bak"), "Rotating backup");
        foreach (var bad in new[] { "{", "null", "{\"Items\":null}", "{\"Items\":[null]}", "{\"Items\":[{\"Req\":null}]}", "{\"Items\":[{\"When\":9223372036854775807}]}" })
        {
            File.WriteAllText(file, bad);
            bool canceled = false;
            try { Store.Load(_ => false); } catch (OperationCanceledException) { canceled = true; }
            Check(canceled && File.ReadAllText(file) == bad, "Cancel recovery preserves " + bad);
            Check(Store.Load(_ => true).Items.Count == 26 && Directory.GetFiles(dir,"*.damaged-*").Any(p => File.ReadAllText(p) == bad), "Restore backup and retain original");
        }
        Check(Store.Save(saved), "Save after recovery");
        saved.Items[0].State = (int)ItemState.Done;
        saved.Items[25].State = saved.Items[24].State = saved.Items[23].State = (int)ItemState.Failed;
        vm = new MainViewModel(saved) { Query = "Video 25" };
        Check(vm.FoundText == "1 of 26" && vm.HasEnded && !vm.HasManyFailed, "Search includes older matches");
        vm.ClearEnded();
        var rows = Store.Load().Items;
        Check(rows.Count == 25 && rows.All(i => i.Id != "25") && !vm.HasEnded, "Clear only matches");
        vm.Undo();
        Check(Store.Load().Items.Select(i => i.Id).SequenceEqual(Enumerable.Range(0,26).Select(i => i.ToString())), "Undo restores order");
        vm.Status = 4;
        vm.TryAllAgain();
        Check(vm.Items.Count(i => i.State == ItemState.Failed) == 2 && vm.FoundText == "0 of 26", "Retry only matching failures");
        vm.Status = 1;
        vm.PauseAll();
        Check(!vm.CanPauseAll && vm.FoundText == "0 of 26", "Pause active matches");
        vm.Status = 2;
        vm.ResumeAll();
        Check(vm.Items.Count(i => i.State == ItemState.Queued) == 1 && !vm.CanResumeAll, "Resume only matching paused rows");
        vm.Query = "";
        vm.Status = 0;
        Check(vm.CompletedCount == 1 && !vm.IsGrabbing, "Waiting is not grabbing");
        vm.Items[25].State = ItemState.Running;
        Check(vm.BothCounts && vm.CompletedCount == 1 && vm.GrabbingCount == 1, "Separate completed and active counts");
        vm.Items[25].State = ItemState.Paused;
        vm.Status = 3;
        vm.ClearEnded();
        Check(Store.Load().Items.Count == 25 && vm.Items.Count(i => i.State == ItemState.Failed) == 2, "Completed filter preserves failures");

        Check(MainViewModel.Links("https://youtu.be/Ab1c2d3e4f5?t=8 https://www.youtube.com/watch?v=Ab1c2d3e4f5 https://youtube.com/shorts/Ab1c2d3e4f5").Length == 1, "YouTube aliases");
        Check(MainViewModel.Links("https://twitter.com/name/status/123?t=99 https://x.com/name/status/123").Length == 1, "X aliases");
        Check(MainViewModel.Links("https://www.instagram.com/reel/Ab_C/ https://instagram.com/p/Ab_C/?ref=abc").Length == 1, "Instagram aliases");
        Check(MainViewModel.Links("https://example.org/a?v=1 https://example.org/a?v=2").Length == 2, "Preserve query IDs");
        Check(MainViewModel.Links("https://youtu.be/Ab1c2d3e4f5 https://youtube.com/watch?v=Ab1c2d3e4f5&list=other").Length == 2, "Keep playlist context");

        vm = new MainViewModel(new Saved());
        for (int n = 0; n < 1000; n++)
            vm.Items.Add(new DownloadItem { Id = n.ToString(), Title = $"row {n}", State = ItemState.Queued });
        vm.ChangePage(0);
        Check(vm.PageRows.Count == 40 && vm.PageText == "Page 1 of 25", "Bound large queue");
        vm.ChangePage(24);
        Check(vm.PageRows.Last().Id == "999" && !vm.NextPage, "Last page");
        vm.Query = "row 999";
        Check(vm.PageRows.Count == 1 && vm.PageRows[0].Id == "999", "Search across pages");
        vm.Query = "";
        vm.PauseAll();
        Check(vm.Items.All(i => i.State == ItemState.Paused), "Pause across pages");
        vm.ResumeAll();
        Check(vm.Items.All(i => i.State == ItemState.Queued), "Resume across pages");

        vm = new MainViewModel(new Saved());
        for (int n = 0; n < 5; n++)
            vm.Items.Add(new DownloadItem { Id = n.ToString(), Title = n == 1 ? "hidden" : "visible", State = n == 3 ? ItemState.Running : ItemState.Queued });
        vm.Query = "visible";
        vm.MoveQueued(vm.Items[0],vm.Items[4]);
        Check(string.Concat(vm.Items.Select(i => i.Id)) == "21430", "Drop preserves hidden and running positions");
        vm.Items[4].State = ItemState.Paused;
        vm.MoveQueued(vm.Items[4],vm.Items[0]);
        Check(string.Concat(vm.Items.Select(i => i.Id)) == "01234", "Reverse drag including paused");
        vm.MoveQueued(vm.Items[3],vm.Items[2]);
        Check(vm.Items[3].Id == "3", "Cannot move a running row");
        vm.SaveNow();
        Check(string.Concat(Store.Load().Items.Select(i => i.Id)) == "01234", "Persist drag order");

        vm = new MainViewModel(new Saved());
        DownloadItem Transfer(string name, ItemState state) => new() { Title = name, State = state, Req = new Request { ExpectBytes = 12 << 20 } };
        var a = Transfer("a", ItemState.Running);
        var b = Transfer("b", ItemState.Running);
        a.Feed("GRAB|downloading|4194304|12582912|NA|1048576");
        b.Feed("GRAB|downloading|4194304|12582912|NA|1048576");
        vm.Items.Add(a); vm.Items.Add(b); vm.Items.Add(Transfer("c", ItemState.Queued)); vm.Items.Add(Transfer("d", ItemState.Paused));
        vm.Query = "a";
        Check(vm.TransferText.Contains("2 MB/s") && vm.TransferText.Contains("14 sec left"), "Combined rate and time include hidden work, exclude paused");
        vm.Items[2].Req.ExpectBytes = 0;
        vm.UpdateTransfer();
        Check(vm.TransferText.Contains("time unknown"), "No invented estimate for unread transfers");
        a.Feed("GRAB|finished|12582912|12582912|NA|1048576");
        b.ResetProgress();
        vm.UpdateTransfer();
        Check(vm.TransferText == "", "Clear speed after completion or reset");
    }
}
