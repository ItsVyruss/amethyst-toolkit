using System.Text.Json;
using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.OneClick;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class OneClickTests
{
    private static Tweak T(string id, bool? recommended = true, bool retired = false, Risk risk = Risk.Safe, string path = @"HKCU\Software\X") => new()
    {
        Id = id, Name = id, Recommended = recommended, Retired = retired, Risk = risk, Impact = "impact",
        Registry = [new RegistryChange { Path = path, Name = id, Value = "1" }],
    };

    private static OneClickStep Step(OneClickPlan plan, string id) => plan.Steps.Single(s => s.Id == id);

    // ---------- Tweaks ----------

    [Fact]
    public void Only_recommended_tweaks_not_yet_applied_are_planned()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs
        {
            Tweaks =
            [
                (T("a"), TweakState.NotApplied),
                (T("b"), TweakState.Applied),                       // applied by hand: not applied again
                (T("c", recommended: null), TweakState.NotApplied), // a preference, never automatic
                (T("d", retired: true), TweakState.NotApplied),     // retired: only ever undone
                (T("e"), new TweakState(TweakStatus.Partial, "1 of 2")),
                (T("f"), new TweakState(TweakStatus.Unavailable, "no")),
            ],
        });
        var step = Step(plan, "tweaks");
        Assert.Equal(PlanState.Ready, step.State);
        Assert.Equal(["a", "e"], step.TargetIds);
        Assert.Equal(["a", "e"], Assert.IsType<TweakJob>(step.Job).Apply);
        Assert.False(step.NeedsAdmin);
        Assert.True(step.Reversible);
    }

    [Fact]
    public void Tweaks_already_applied_make_the_step_already_done()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs { Tweaks = [(T("a"), TweakState.Applied)] });
        var step = Step(plan, "tweaks");
        Assert.Equal(PlanState.AlreadyDone, step.State);
        Assert.Null(step.Job);
        Assert.DoesNotContain(step, plan.Runnable);
    }

    [Fact]
    public void Machine_wide_or_risky_tweaks_need_admin_and_carry_a_warning()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs { Tweaks = [(T("m", risk: Risk.Moderate, path: @"HKLM\SOFTWARE\X"), TweakState.NotApplied)] });
        var step = Step(plan, "tweaks");
        Assert.True(step.NeedsAdmin);
        Assert.Single(step.Warnings);
    }

    // ---------- Playbooks ----------

    private static PlaybookEntry Entry(string id, string name = "Other") => new() { Id = id, Name = name, Title = id, ActiveVersion = "1.0", SelectedOptions = ["opt"] };

    private static PlaybookRun Run(string version, bool rolledBack) => new()
    {
        Version = version, RolledBack = rolledBack, Finished = DateTime.Now,
        Actions = [new ActionRunResult { Outcome = ActionOutcome.Applied }],
    };

    private static List<PlaybookAction> Actions(params string[] types) => types.Select(t => new PlaybookAction { Type = t }).ToList();

    [Fact]
    public void A_playbook_already_applied_is_not_applied_twice()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs
        {
            Playbooks = [Entry("pb")], PlaybookRuns = _ => [Run("1.0", rolledBack: false)], PlaybookActions = _ => Actions("registryValue"),
        });
        Assert.Equal(PlanState.AlreadyDone, Step(plan, "playbook").State);
        Assert.Null(Step(plan, "playbook").Job);
    }

    [Fact]
    public void A_rolled_back_or_older_run_doesnt_count_as_applied()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs
        {
            Playbooks = [Entry("pb")], PlaybookRuns = _ => [Run("1.0", rolledBack: true), Run("0.9", rolledBack: false)],
            PlaybookActions = _ => Actions("registryValue", "service"),
        });
        var step = Step(plan, "playbook");
        Assert.Equal(PlanState.Ready, step.State);
        var job = Assert.IsType<PlaybookApplyJob>(step.Job);
        Assert.Equal("pb", job.PlaybookId);
        Assert.Equal("1.0", job.Version);
        Assert.Equal(["opt"], job.Options); // the options chosen on the Playbooks page
        Assert.True(step.Reversible);
        Assert.True(step.NeedsAdmin);
    }

    [Fact]
    public void Irreversible_playbook_actions_are_flagged()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs { Playbooks = [Entry("pb")], PlaybookActions = _ => Actions("registryValue", "appx", "cmd", "unknownThing") });
        var step = Step(plan, "playbook");
        Assert.False(step.Reversible);
        Assert.Contains(step.Warnings, w => w.Contains("2 of the playbook's actions"));
        Assert.Contains(step.Warnings, w => w.Contains("1 action(s) aren't supported"));
    }

    [Fact]
    public void Amethyst_never_chooses_between_several_unofficial_playbooks()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs { Playbooks = [Entry("a"), Entry("b")], PlaybookActions = _ => Actions("registryValue") });
        Assert.Equal(PlanState.Unavailable, Step(plan, "playbook").State);

        var withOfficial = OneClickPlanner.Build(new OneClickInputs { Playbooks = [Entry("a"), Entry("amethyst", PlaybookSources.OfficialName)], PlaybookActions = _ => Actions("registryValue") });
        Assert.Equal("amethyst", Assert.IsType<PlaybookApplyJob>(Step(withOfficial, "playbook").Job).PlaybookId);
    }

    [Fact]
    public void No_playbook_imported_is_unavailable()
    {
        var step = Step(OneClickPlanner.Build(new OneClickInputs()), "playbook");
        Assert.Equal(PlanState.Unavailable, step.State);
        Assert.Contains("Import", step.Reason);
    }

    // ---------- GPU ----------

    private static GpuComponent C(string id, PresetLevel preset, RemovalMethod method, bool done = false, ComponentCategory cat = ComponentCategory.Background) =>
        new() { Id = id, Name = id, Vendor = GpuVendor.Nvidia, Preset = preset, Method = method, AlreadyDone = done, Category = cat };

    [Fact]
    public void Gpu_step_takes_only_the_reversible_part_of_the_recommended_preset()
    {
        var scan = new GpuScanResult
        {
            Installations =
            [
                new GpuInstallation
                {
                    Vendor = GpuVendor.Nvidia,
                    Components =
                    [
                        C("task", PresetLevel.Recommended, RemovalMethod.DisableTask),
                        C("svc", PresetLevel.Recommended, RemovalMethod.DisableService),
                        C("files", PresetLevel.Recommended, RemovalMethod.DeleteFiles),     // irreversible: left to the GPU page
                        C("app", PresetLevel.Minimal, RemovalMethod.Uninstall),             // not in Recommended
                        C("done", PresetLevel.Recommended, RemovalMethod.DisableTask, done: true),
                        C("driver", PresetLevel.Recommended, RemovalMethod.DisableService, cat: ComponentCategory.Essential),
                    ],
                },
            ],
        };
        var step = Step(OneClickPlanner.Build(new OneClickInputs { Gpu = scan }), "gpu-nvidia");
        Assert.Equal(PlanState.Ready, step.State);
        Assert.Equal(["task", "svc"], Assert.IsType<GpuDebloatJob>(step.Job).ComponentIds);
        Assert.True(step.Reversible);

        var busy = Step(OneClickPlanner.Build(new OneClickInputs { Gpu = scan, GpuBusy = true }), "gpu-nvidia");
        Assert.Equal(PlanState.Unavailable, busy.State);
    }

    // ---------- Hand-offs ----------

    [Fact]
    public void Bios_and_driver_installs_are_never_steps()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs
        {
            Hardware = new BiosHardware { BiosVendor = "American Megatrends International, LLC.", CpuVendor = "AMD" },
            BiosPresets = [new BiosPreset { Id = "amd", Title = "AMD", Platform = "AMD", Bundled = true, Settings = [new() { Name = "X", Value = "1" }] }],
        });
        Assert.DoesNotContain(plan.Steps, s => s.Job is BiosApplyJob or BiosReadJob or GpuDriverInstallJob);
        Assert.Contains(plan.HandOffs, h => h.ManualPage == "bios");
        Assert.Contains(plan.HandOffs, h => h.ManualPage == "gpudebloat");
    }

    [Fact]
    public void Non_ami_firmware_is_reported_as_unsupported()
    {
        var plan = OneClickPlanner.Build(new OneClickInputs { Hardware = new BiosHardware { BiosVendor = "Dell Inc.", CpuVendor = "Intel" } });
        Assert.Equal("Not supported", plan.HandOffs.Single(h => h.ManualPage == "bios").Status);
    }

    // ---------- Sequence job ----------

    [Fact]
    public void Sequence_jobs_survive_the_trip_to_the_elevated_worker()
    {
        OperationJob job = new SequenceJob
        {
            Title = "seq", CancelFile = @"C:\x.cancel",
            Steps = [new SequenceStep { Id = "t", Job = new TweakJob { Title = "tw", Apply = ["a"] } }, new SequenceStep { Id = "p", Job = new PlaybookApplyJob { PlaybookId = "pb" } }],
        };
        var back = Assert.IsType<SequenceJob>(JsonSerializer.Deserialize<OperationJob>(JsonSerializer.SerializeToUtf8Bytes(job, Json.Options), Json.Options));
        Assert.Equal(@"C:\x.cancel", back.CancelFile);
        Assert.Equal(["a"], Assert.IsType<TweakJob>(back.Steps[0].Job).Apply);
        Assert.Equal("pb", Assert.IsType<PlaybookApplyJob>(back.Steps[1].Job).PlaybookId);
    }

    [Fact]
    public async Task Sequence_runs_each_step_and_stops_between_steps_when_cancelled()
    {
        using var env = new TestEnv();
        var cancel = Path.Combine(env.DataDir, "stop.cancel");
        Directory.CreateDirectory(env.DataDir);
        // Unknown tweak ids: the tweak job runs and reports them without touching the registry.
        var seq = new SequenceJob
        {
            Title = "seq", CancelFile = cancel,
            Steps = [new SequenceStep { Id = "one", Job = new TweakJob { Title = "one", Apply = ["missing.one"] } }, new SequenceStep { Id = "two", Job = new TweakJob { Title = "two", Apply = ["missing.two"] } }],
        };
        var reports = new List<JobProgress>();
        var result = await JobRunner.RunAsync(seq, progress: new SyncProgress(reports.Add));
        Assert.Equal(["one", "two"], result.Steps!.Select(s => s.Id));
        Assert.All(result.Steps!, s => Assert.True(s.Ran));
        Assert.Equal("Unknown tweak id", result.Steps![1].Result.Results.Single().Message);
        Assert.Contains(reports, p => p.Done == JobRunner.StepScale && p.Step == "two"); // step two started at index 1

        File.WriteAllText(cancel, "");
        var stopped = await JobRunner.RunAsync(seq);
        Assert.All(stopped.Steps!, s => Assert.False(s.Ran));
        Assert.All(stopped.Steps!, s => Assert.Empty(s.Result.Results));
    }

    [Fact]
    public async Task A_sequence_inside_a_sequence_is_refused()
    {
        var seq = new SequenceJob { Steps = [new SequenceStep { Id = "x", Job = new SequenceJob() }] };
        var result = await JobRunner.RunAsync(seq);
        Assert.False(result.Steps!.Single().Ran);
        Assert.NotNull(result.Steps!.Single().Result.Error);
    }

    private sealed class SyncProgress(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }

    // ---------- Runner ----------

    private static OneClickPlan RunnerPlan() => new()
    {
        Steps =
        [
            new OneClickStep { Id = "admin1", Kind = OneClickStepKind.Tweaks, Title = "Admin one", State = PlanState.Ready, NeedsAdmin = true, Reversible = true, Restart = RestartRequirement.Reboot, Job = new TweakJob { Title = "a1" } },
            new OneClickStep { Id = "admin2", Kind = OneClickStepKind.GpuDebloat, Title = "Admin two", State = PlanState.Ready, NeedsAdmin = true, Reversible = true, Job = new GpuDebloatJob { Title = "a2" } },
            new OneClickStep { Id = "local", Kind = OneClickStepKind.Cleanup, Title = "Local", State = PlanState.Ready, Job = new ActionJob { Title = "l" } },
            new OneClickStep { Id = "done", Kind = OneClickStepKind.Playbook, Title = "Done already", State = PlanState.AlreadyDone, Reason = "applied before" },
            new OneClickStep { Id = "verify", Kind = OneClickStepKind.Verify, Title = "Verify", State = PlanState.Ready },
        ],
    };

    private static JobResult Ok(SequenceJob job, Func<string, bool>? success = null) => new()
    {
        Steps = job.Steps.Select(s => new SequenceStepResult
        {
            Id = s.Id, Ran = true,
            Result = new JobResult { Results = [new TweakResult(s.Id, s.Id, success?.Invoke(s.Id) ?? true, "msg")] },
        }).ToList(),
    };

    [Fact]
    public async Task Runner_batches_admin_steps_into_one_prompt_and_verifies()
    {
        using var env = new TestEnv();
        var calls = new List<(List<string> Ids, bool Admin, bool RestorePoint)>();
        var verified = new List<string>();
        var runner = new OneClickRunner((job, admin, rp, _) =>
        {
            calls.Add((job.Steps.Select(s => s.Id).ToList(), admin, rp));
            return Task.FromResult<JobResult?>(Ok(job, id => id != "admin2"));
        }, (step, _) =>
        {
            verified.Add(step.Id);
            return Task.FromResult((StepOutcome.Completed, "fine", new List<OneClickItemResult>()));
        });
        var plan = RunnerPlan();
        var run = await runner.ExecuteAsync(plan, new HashSet<string> { "admin1", "admin2", "local", "verify" });

        Assert.Equal(2, calls.Count);
        Assert.Equal(["admin1", "admin2"], calls[0].Ids);
        Assert.True(calls[0].Admin && calls[0].RestorePoint);
        Assert.Equal(["local"], calls[1].Ids);
        Assert.False(calls[1].Admin || calls[1].RestorePoint); // one restore point per run
        Assert.Equal(StepOutcome.Completed, run.Steps.Single(s => s.Id == "admin1").Outcome);
        Assert.Equal(StepOutcome.Failed, run.Steps.Single(s => s.Id == "admin2").Outcome);
        Assert.Equal(StepOutcome.Skipped, run.Steps.Single(s => s.Id == "done").Outcome);
        Assert.Contains("Already in place", run.Steps.Single(s => s.Id == "done").Message);
        Assert.Equal(["admin1", "admin2"], verified); // cleanup isn't verified; skipped steps aren't either
        Assert.Equal(OperationOutcome.Partial, run.Overall);
        Assert.Contains(run.FollowUps, f => f.Contains("Restart Windows"));

        // Saved, with a readable report, and listed in the app's history.
        var saved = Assert.Single(OneClickHistory.Runs());
        Assert.Equal(run.RunId, saved.RunId);
        var report = OneClickHistory.Report(saved);
        Assert.Contains("[Failed] Admin two", report);
        Assert.Contains("[Skipped] Done already", report);
        Assert.Contains(OperationHistory.Recent(100), r => r.Area == "One-Click Optimization" && r.Title == "Admin two" && r.Outcome == OperationOutcome.Failed);
    }

    [Fact]
    public async Task Declining_the_prompt_runs_nothing_and_says_so()
    {
        using var env = new TestEnv();
        var runner = new OneClickRunner((_, admin, _, _) => Task.FromResult<JobResult?>(admin ? null : new JobResult()),
            (_, _) => throw new InvalidOperationException("nothing should be verified"));
        var run = await runner.ExecuteAsync(RunnerPlan(), new HashSet<string> { "admin1", "verify" });
        Assert.True(run.Cancelled);
        Assert.Equal(StepOutcome.Cancelled, run.Steps.Single(s => s.Id == "admin1").Outcome);
        Assert.Equal(StepOutcome.Skipped, run.Steps.Single(s => s.Id == "local").Outcome); // not selected
        Assert.Equal(StepOutcome.Skipped, run.Steps.Single(s => s.Id == "verify").Outcome);
        Assert.Equal(OperationOutcome.Cancelled, run.Overall);
        Assert.Empty(run.FollowUps);
    }

    [Fact]
    public async Task Steps_not_started_before_a_cancel_are_reported_as_cancelled()
    {
        using var env = new TestEnv();
        var runner = new OneClickRunner((job, _, _, _) => Task.FromResult<JobResult?>(new JobResult
        {
            Steps = [new SequenceStepResult { Id = job.Steps[0].Id, Ran = true, Result = new JobResult() }, .. job.Steps.Skip(1).Select(s => new SequenceStepResult { Id = s.Id, Ran = false })],
        }), (_, _) => Task.FromResult((StepOutcome.Completed, "", new List<OneClickItemResult>())));
        var run = await runner.ExecuteAsync(RunnerPlan(), new HashSet<string> { "admin1", "admin2" });
        Assert.Equal(StepOutcome.Completed, run.Steps.Single(s => s.Id == "admin1").Outcome);
        Assert.Equal(StepOutcome.Cancelled, run.Steps.Single(s => s.Id == "admin2").Outcome);
        Assert.True(run.Cancelled);
    }
}
