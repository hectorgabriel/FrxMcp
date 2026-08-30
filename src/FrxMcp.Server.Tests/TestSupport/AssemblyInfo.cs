// FastReport keeps engine settings (script security, web mode) in a process-wide static
// FastReport.Utils.Config, so tests that touch the engine cannot safely run alongside each other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
