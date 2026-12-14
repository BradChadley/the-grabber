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
    }
}
