using Bonsai;
using Bonsai.Harp;
using CoenRigs.Audio;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Trials;
using OptoDevice = UclOpenCoenDomeDecisionMakingTask.OptoDevice;
using CoenRigs.Rigs;
using CoenRigs.Opto;
using CoenRigs.Zapit;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using UclOpenCoenDomeDecisionMakingTask;
using ConditionTarget = UclOpenCoenDomeDecisionMakingTask.Target;
using LabSpouts = CoenRigs.Trials.Spouts;
using BuiltTrialCondition = CoenRigs.Trials.BuiltTrialCondition<UclOpenCoenDomeDecisionMakingTask.UclOpenCoenDomeDecisionMakingTaskParameters>;
using TaskParameters = UclOpenCoenDomeDecisionMakingTask.UclOpenCoenDomeDecisionMakingTaskParameters;

// The tests build a trial by hand with its combination's values (Trial.values), as every drawn trial has them.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Extensions.Tests")]

/// <summary>One trial as drawn: the lab's conditioned trial (CoenRigs.Trials ConditionedTrial: trialNumber, trialType,
/// trialConditionId, trialCombinationId, itiSeconds, rewardOfferedUl, the stimulus, the laser, autoReward) and this task's
/// own; its fields are named as the trial log's columns where they are one. Every other value is its combination's
/// (values), read per trial.</summary>
public class Trial : ConditionedTrial, IOptoDurationTrial, ISpoutTrial
{
    double IOptoDurationTrial.LaserDurationSeconds { get { return values.Optogenetics.LaserDurationSeconds[0] ?? 0; } }

    public string target;              // left or right; in discriminationGoNoGo go or noGo; on a trial with no right answer noReward or random (TargetWords)
    public bool singleSpoutOffered;    // only the target's spout came in (TrialDraw: go/no-go, or a scored trial with the spouts moving and the draw)
    public int repeatCount;            // 0 for a new draw
    public double visualInitialAzimuthDeg;  // NaN with no grating (visualInitialContrast 0), as the sound's when none plays
    public double gratingAzimuthDeg;   // what the renderer starts the grating at (not logged): visualInitialAzimuthDeg, 0 with no grating (hidden at contrast 0)
    public int auditorySoundFileIndex;
    public bool probeHeads;            // a random trial's coin: heads rewards a choice, tails does not (penalised only with penaliseRandomProbes)
    internal UclOpenCoenDomeDecisionMakingTaskParameters values;  // its combination's values, which the rules read per trial

    // The grating's shape as the renderer draws it, and the pulse rate the grating and the sound share: its combination's
    // values (each list field its one entry), read per trial, not copied; main.bonsai's selectors read these.

    /// <summary>The grating's elevation, in degrees: its combination's visualStimulus.initialElevationDeg.</summary>
    public double VisualInitialElevationDeg { get { return values.VisualStimulus.InitialElevationDeg[0]; } }

    /// <summary>The grating's Gaussian window sigma, in degrees: its combination's visualStimulus.initialSigmaDeg.</summary>
    public double VisualInitialSigmaDeg { get { return values.VisualStimulus.InitialSigmaDeg[0]; } }

    /// <summary>The grating's stripe orientation, in degrees: its combination's visualStimulus.initialOrientationDeg.</summary>
    public double VisualInitialOrientationDeg { get { return values.VisualStimulus.InitialOrientationDeg[0]; } }

    /// <summary>The grating's spatial frequency, in cycles per degree: its combination's visualStimulus.initialSpatialFrequencyCpd.</summary>
    public double VisualInitialSpatialFrequencyCpd { get { return values.VisualStimulus.InitialSpatialFrequencyCpd[0]; } }

    /// <summary>The grating's drift rate, in Hz: its combination's visualStimulus.initialTemporalFrequencyHz.</summary>
    public double VisualInitialTemporalFrequencyHz { get { return values.VisualStimulus.InitialTemporalFrequencyHz[0]; } }

    /// <summary>Pulses a second of the grating and the sound: its combination's stimulus.rateHz.</summary>
    public double StimulusRateHz { get { return values.Stimulus.RateHz[0]; } }

    /// <summary>Whether the used spouts are always in on this trial (its combination's spouts.alwaysIn).</summary>
    public bool SpoutsAlwaysIn { get { return values.Spouts.AlwaysIn[0]; } }

    /// <summary>The bias move the previous trial's outcome set off (TrialOutcome.BiasMove), or null: sent to LickSpoutStage.Moves at this trial's Iti event.</summary>
    public SpoutMove BiasMove { get; internal set; }

    /// <summary>Where the spouts go at the SpoutsIn cue: the target's alone on a single-spout trial (go/no-go: the left), else both in.</summary>
    public LickSpoutCommand SpoutsInCommand
    {
        get { return singleSpoutOffered ? LabSpouts.Only(target == TargetWords.Right ? "right" : "left") : LickSpoutCommand.SpoutsIn; }
    }

    public Trial Clone()
    {
        return (Trial)MemberwiseClone();
    }
}

[Combinator]
[Description("Reads the task file's text into the task (CoenRigs.Core TaskYaml.Read): as DeserializeFromYaml, but a trial condition's set values keep their YAML types (numbers, bools), so Settings_Task logs them as such.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ReadTask
{
    public IObservable<UclOpenCoenDomeDecisionMakingTaskLogic> Process(IObservable<string> source)
    {
        return source.Select(text => TaskYaml.Read<UclOpenCoenDomeDecisionMakingTaskLogic>(text));
    }
}

[Combinator]
[Description("Checks the task at Go and gives the trials' rules (TrialRules, tested C#): curriculum is present and well formed, each trial condition builds and the draw's rules hold on rig.yml's speakers for the task and every condition (TrialDraw.CheckTask), and its optogenetics the lab's rules (CoenRigs.Opto OptoExperiment: optogenetics.device this experiment's, with Zapit-Bonsai the experiment's Zapit bank, the lead, the laser's end and limit, the trigger line's pulse). Inputs: the task file's text and rig.yml; Zapit.Bank (none on a rig without ZapitDaq or before the setup loads one); ZapitRig (ConnectOptoForTask's: a value when ZapitDaq opened at launch). Stops the workflow naming every problem.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class CheckTaskAtGo
{
    public IObservable<TrialRules> Process(IObservable<Tuple<string, LabRig>> source, IObservable<ZapitBank> bank, IObservable<CoenRigs.Rigs.ZapitRig> zapitRig)
    {
        // The bank as loaded at Go, null when none was: a rig without Zapit never loads one, and needs none without optogenetics.
        // Zapit.Bank is a BehaviorSubject, subscribed first, so its last bank is in hand before the task text comes, once.
        // ZapitRig is an AsyncSubject settled at launch: a value when ZapitDaq opened, none when it stayed closed.
        var opened = zapitRig.Select(_ => true).Concat(Observable.Return(false)).Take(1);
        return bank.StartWith((ZapitBank)null).CombineLatest(source, (loaded, input) => Tuple.Create(input, loaded)).Take(1)
            .Zip(opened, (x, daq) => TrialRules.Create(x.Item1.Item1, x.Item1.Item2, x.Item2, daq))
            .Do(rules => Warn(rules, Console.Error));
    }

    /// <summary>The rules' warning (TrialRules.Warning, OptoExperiment's), if any, as one line on Bonsai's standard error, as
    /// lib-coen-rigs' HarpClockAgrees warns: the workflow has no other channel for a warning that lets Go through.</summary>
    public static void Warn(TrialRules rules, TextWriter error)
    {
        if (!string.IsNullOrEmpty(rules.Warning)) error.WriteLine("CheckTaskAtGo: warning: " + rules.Warning + ".");
    }
}

/// <summary>Every word the target column holds, in the task file's spelling: the sides left and right, discriminationGoNoGo's go
/// and noGo, and on a trial with no right answer (a probe, outcome probe) noReward (never rewarded or penalised) or random
/// (a choice rewarded on a coin's heads; penalised on tails only with penaliseRandomProbes).</summary>
public static class TargetWords
{
    public const string Left = "left";
    public const string Right = "right";
    public const string Go = "go";
    public const string NoGo = "noGo";
    public const string NoReward = "noReward";
    public const string Random = "random";
}

/// <summary>What the mouse chose (the choice column), in the target's spelling: left or right, in discriminationGoNoGo go
/// (thresholdLicks at the one spout), and noResponse when the window closed with none.</summary>
public static class Choice
{
    public const string Left = "left";
    public const string Right = "right";
    public const string Go = "go";
    public const string NoResponse = "noResponse";
}

/// <summary>The draw's state and rules, apart from Bonsai so a test can run them.</summary>
public class TrialDraw
{
    /// <summary>What the draw reads from the task schema (TaskSchema.Generated.cs).</summary>
    public static readonly ConditionsSchema Schema = new ConditionsSchema(TaskSchema.ExperimentFields, TaskSchema.ListFields, TaskSchema.MaxCombinations, TaskSchema.TrialTypes);

    readonly UclOpenCoenDomeDecisionMakingTaskParameters task;
    readonly List<BuiltTrialCondition> conditions;
    readonly EqualisedSpeakerArray speakers;
    readonly Random random;
    readonly OptoExperiment opto;
    Trial last;
    int drawn;

    /// <summary>The seed the random stream started from: the task's rngSeed, or one drawn when it is null.</summary>
    public int Seed { get; private set; }

    /// <summary>The task as the file gives it, before any condition's set.</summary>
    public UclOpenCoenDomeDecisionMakingTaskParameters Task { get { return task; } }

    /// <summary>The conditions as built at Go, in trialConditions' order.</summary>
    public IList<BuiltTrialCondition> Conditions { get { return conditions; } }

    /// <summary>The experiment's optogenetics (CoenRigs.Opto OptoExperiment): its device, laser timing and each trial's draw.</summary>
    public OptoExperiment Opto { get { return opto; } }

    /// <summary>The draw of a task file's text (as rig-control wrote it at launch) on a rig's speakers, its optogenetics the
    /// lab's experiment <paramref name="optogenetics"/> builds from the task and its conditions (TrialRules.Create: on the
    /// rig, with the Zapit bank and ZapitDaq at Go). Throws naming every problem, the optogenetics' too.</summary>
    public TrialDraw(string taskText, EqualisedSpeakerArray speakers, Func<TaskParameters, IList<BuiltTrialCondition>, OptoExperiment> optogenetics)
    {
        conditions = CheckTask(taskText, speakers, out task);
        this.speakers = speakers;
        opto = optogenetics(task, conditions);
        if (opto.Problems.Count > 0) throw new InvalidOperationException("The task cannot be run: " + string.Join("; ", opto.Problems) + ".");
        Seed = RngSeed.Resolve(task.RngSeed);
        random = new Random(Seed);
    }

    /// <summary>The task the text holds and its conditions as drawn (CoenRigs.Trials TrialConditions.Build); throws unless the task file's curriculum (the
    /// only record of the stage, which app-rig-control fills at launch) is present and well formed and the task and every condition can be run on
    /// these speakers, naming every problem.</summary>
    public static List<BuiltTrialCondition> CheckTask(string taskText, EqualisedSpeakerArray speakers, out UclOpenCoenDomeDecisionMakingTaskParameters task)
    {
        task = TaskYaml.Read<UclOpenCoenDomeDecisionMakingTaskLogic>(taskText).TaskParameters;
        var curriculumProblem = CurriculumCheck.Problem(task.Curriculum);
        if (curriculumProblem != null) throw new InvalidOperationException("The task file's curriculum " + curriculumProblem + ": launch it from app-rig-control, which writes the stage's values and fills it.");
        var problems = new List<string>();
        Check(problems, task, speakers);
        if (task.Target != null) problems.Add("target is each trial condition's (its set's target), not the task's");
        var built = problems.Count == 0 ? TrialConditions.Build(taskText, task, t => TaskYaml.Read<UclOpenCoenDomeDecisionMakingTaskLogic>(t).TaskParameters, Schema, problems) : null;
        if (built != null)
        {
            BetweenTrials(problems, built.Where(c => c.Weight > 0).SelectMany(c => c.Combinations).Select(m => m.Task).ToList());
            // Every combination of every condition, each problem named by its condition (a value the task's own check
            // already named is said once).
            foreach (var condition in built)
            {
                foreach (var combination in condition.Combinations)
                {
                    var own = new List<string>();
                    Check(own, combination.Task, speakers);
                    var target = combination.Task.Target;
                    if (target == null) own.Add("needs a target in its set");
                    else if ((target == ConditionTarget.Random || target == ConditionTarget.NoReward) && combination.Task.Repeats.RepeatOn == RepeatOn.NotCorrect)
                    {
                        // The condition's, not the combination's: said once however many combinations it has
                        problems.Add(condition.Where + ": a probe (target random or noReward) needs repeats.repeatOn never or noResponse, not notCorrect");
                    }
                    problems.AddRange(own.Select(p => condition.Where + (combination.Picks.Length == 0 ? "" : " with " + combination.Picks) + ": " + p));
                }
            }
        }
        if (problems.Count > 0) throw new InvalidOperationException("The task cannot be run: " + string.Join("; ", problems.Distinct()) + ".");
        return built;
    }

    /// <summary>The timing rules between a trial and the next, each drawn from any weighted combination (task.py
    /// _between_trials): the lab's spouts (CoenRigs.Trials Spouts.BetweenTrialsProblems: the longest rewardConsumptionSeconds
    /// plus the longest lead within the shortest itiMinSeconds) and stimulus off between trials
    /// (StimulusTiming.BetweenTrialsProblems: as its stimulusToEarliestOutcomeSeconds, where the outcome to next interval
    /// starts counting, each trial's end, TrialEndSeconds; the shortest outcome to next interval 0, MinOutcomeToItiSeconds),
    /// and the laser's, OptoExperiment's (CoenRigs.Opto).</summary>
    static void BetweenTrials(List<string> problems, List<UclOpenCoenDomeDecisionMakingTaskParameters> tasks)
    {
        if (tasks.Count == 0) return;
        var iti = tasks.Select(t => t.TrialStructure.ItiMinSeconds[0]).ToList();
        problems.AddRange(LabSpouts.BetweenTrialsProblems(tasks.Select(t => t.Spouts.StimulusToSpoutsInSeconds[0]), tasks.Select(t => t.Spouts.AlwaysIn[0]),
            tasks.Select(t => t.Spouts.RewardConsumptionSeconds[0]), iti));
        problems.AddRange(StimulusTiming.BetweenTrialsProblems(tasks.Select(t => t.Stimulus.DurationSeconds[0]), tasks.Select(t => TrialEndSeconds(t.TrialStructure)),
            tasks.Select(t => t.Stimulus.ResponseToStimulusOffSeconds[0]), iti, MinOutcomeToItiSeconds));
    }

    /// <summary>From stimulus onset to the trial's end, in seconds: the response window's end (stimulusToResponseWindowSeconds +
    /// responseWindowSeconds), as the window always runs in full (responseWindowAlwaysFull), so the next interval (after any
    /// penalty timeout) starts there whatever the mouse does. A choice gives its outcome sooner, but the next trial's stimulus
    /// and trigger count from here. Without a responseWindowSeconds (refused at Go) the window's opening, the soonest outcome.
    /// A combination's: each list field its one entry.</summary>
    public static double TrialEndSeconds(TrialStructure structure)
    {
        return structure.StimulusToResponseWindowSeconds[0] + (structure.ResponseWindowSeconds[0] ?? 0);
    }

    /// <summary>The shortest outcome to next interval a trial can have (CoenRigs.Trials StimulusTiming: the shortest penalty
    /// timeout among the outcomes that can occur, 0 where a reward or neither can come): 0 in every task here, as every trial
    /// can end rewarded or neither (a correct choice, a random probe's heads, a go/no-go miss or withheld noGo, a no-reward
    /// probe), and a rewarded trial's interval starts at its end (task.py's same 0). Its end is the response window's
    /// (responseWindowAlwaysFull, TrialEndSeconds), so the checks that count to the next trial count from there; the check of
    /// responseToStimulusOffSeconds counts from the outcome itself, which on a miss or a last-moment choice is that end.</summary>
    public const double MinOutcomeToItiSeconds = 0;

    // Each penalty kind's sound levels (each a number of dBFS RMS or mute, NaN, at most the peak limit) and timeouts, every entry.
    static void PenaltyLevel(List<string> problems, string block, PenaltyCost cost)
    {
        if (cost.Sound == null) { problems.Add(block + ".sound must be given"); return; }
        foreach (var entry in cost.Sound.LevelDbfs)
        {
            double level = double.NaN;
            try { level = SoundLevels.Parse(entry); }
            catch (InvalidOperationException e) { problems.Add(block + ".sound.levelDbfs: " + e.Message); }
            if (level > SoundLevel.PeakLimitDbfs) problems.Add(string.Format("{0}.sound.levelDbfs {1} is above {2} dBFS", block, level, SoundLevel.PeakLimitDbfs));
        }
        if (cost.TimeoutSeconds.Any(t => !(t >= 0) || double.IsInfinity(t))) problems.Add(block + ".timeoutSeconds must each be a finite number, 0 or more");
        if (cost.Flash == null) problems.Add(block + ".flash must be given");
    }

    /// <summary>Each list field of the task (TaskSchema.ListFields) by path, with its entries (null when the field is left
    /// out); none under a block that is null or left out (penalty.noResponse null).</summary>
    internal static IEnumerable<KeyValuePair<string, System.Collections.IList>> Lists(UclOpenCoenDomeDecisionMakingTaskParameters task)
    {
        foreach (var path in TaskSchema.ListFields)
        {
            object at = task;
            var parts = path.Split('.');
            for (int i = 0; i < parts.Length && at != null; i++)
            {
                var name = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
                var property = at.GetType().GetProperty(name);
                if (property == null) throw new InvalidOperationException("TaskSchema.ListFields names " + path + ", which the task's class has no " + name + " for");
                if (i == parts.Length - 1) yield return new KeyValuePair<string, System.Collections.IList>(path, (System.Collections.IList)property.GetValue(at, null));
                else at = property.GetValue(at, null);
            }
        }
    }

    // Bonsai reads the task file without pydantic, so what the draw needs is checked again here; x-rules are Python's alone
    // (task.py in check-workflow, app-rig-control at launch). Every task value is a list: each entry is checked on its own,
    // and the rules between fields (task.py's single) only where every list holds one entry, as in each combination, which
    // CheckTask checks with this same method.
    static void Check(List<string> problems, UclOpenCoenDomeDecisionMakingTaskParameters task, EqualisedSpeakerArray speakers)
    {
        if (task.Repeats == null || task.Spouts == null || task.Stimulus == null || task.AuditoryStimulus == null || task.VisualStimulus == null
            || task.TrialStructure == null || task.Reward == null || task.Response == null || task.Optogenetics == null)
        {
            problems.Add("repeats, spouts, stimulus, visualStimulus, auditoryStimulus, trialStructure, reward, response and optogenetics must be given");
            return;
        }
        // A list field needs an entry: a combination reads its one entry (an empty list would throw at the draw, not at Go).
        var lists = Lists(task).ToList();
        var empty = lists.Where(l => l.Value == null || l.Value.Count == 0).Select(l => l.Key).ToList();
        if (empty.Count > 0)
        {
            problems.AddRange(empty.Select(path => path + " needs at least one entry"));
            return;
        }
        if (task.Repeats.MaxRepeats < 0) problems.Add("repeats.maxRepeats must be 0 or more");
        // x-rules (task.py): never exactly when maxRepeats is 0, checked here too, as Go is the last check of an edited task file.
        else if (task.Repeats.RepeatOn == RepeatOn.Never && task.Repeats.MaxRepeats > 0) problems.Add("repeats.repeatOn never needs repeats.maxRepeats 0");
        else if (task.Repeats.RepeatOn != RepeatOn.Never && task.Repeats.MaxRepeats == 0) problems.Add("repeats.maxRepeats 0 needs repeats.repeatOn never");
        var visual = task.VisualStimulus;
        if (visual.InitialContrast.Any(c => !(c >= 0) || double.IsInfinity(c))) problems.Add("visualStimulus.initialContrast must each be a finite number, 0 or more");
        // The sound's levels: each a number of dBFS RMS or mute (NaN), at most the peak limit.
        var levels = new List<double>();
        foreach (var entry in task.AuditoryStimulus.InitialLevelDbfs)
        {
            try { levels.Add(SoundLevels.Parse(entry)); }
            catch (InvalidOperationException e) { problems.Add("auditoryStimulus.initialLevelDbfs: " + e.Message); }
        }
        foreach (var level in levels.Where(l => l > SoundLevel.PeakLimitDbfs)) problems.Add(string.Format("auditoryStimulus.initialLevelDbfs {0} is above {1} dBFS", level, SoundLevel.PeakLimitDbfs));
        // Each penalty kind's own full values (lib-coen-rigs Penalties): penalty.incorrect always; penalty.noResponse null
        // exactly when no miss is penalised (Penalties.Problems). discriminationGoNoGo never penalises a miss, so a
        // penalty.noResponse there would never be used (task.py's x-rule).
        if (task.Penalty == null || task.Penalty.Incorrect == null) problems.Add("penalty.incorrect must be given");
        else PenaltyLevel(problems, "penalty.incorrect", task.Penalty.Incorrect);
        var miss = task.Penalty == null ? null : task.Penalty.NoResponse;
        if (miss != null) PenaltyLevel(problems, "penalty.noResponse", miss);
        if (task.TaskType == TaskType.DiscriminationGoNoGo && miss != null) problems.Add("penalty.noResponse must be null in discriminationGoNoGo, which never penalises a miss");
        // The reward tone (task.py's same rule): this workflow has no tone sound to play yet, so only mute.
        foreach (var entry in task.Reward.Tone == null ? new List<object>() : task.Reward.Tone.LevelDbfs)
        {
            double tone = double.NaN;
            try { tone = SoundLevels.Parse(entry); }
            catch (InvalidOperationException e) { problems.Add("reward.tone.levelDbfs: " + e.Message); }
            if (!double.IsNaN(tone)) problems.Add("reward.tone.levelDbfs must be mute: this workflow has no reward tone sound to play yet");
        }
        // The positions (task.py's same rules): each grating azimuth signed and never 0 (its sign is the side); each sound
        // azimuth a number in range or "all".
        if (visual.InitialElevationDeg.Any(e => !(e >= -90 && e <= 90))) problems.Add("visualStimulus.initialElevationDeg must each be in [-90, 90]");
        if (task.AuditoryStimulus.InitialElevationDeg.Any(e => !(e >= -90 && e <= 90))) problems.Add("auditoryStimulus.initialElevationDeg must each be in [-90, 90]");
        foreach (var listed in visual.InitialAzimuthDeg)
        {
            if (!(listed >= -180 && listed <= 180)) problems.Add(string.Format("visualStimulus.initialAzimuthDeg value {0} is outside [-180, 180]", listed));
            else if (listed == 0) problems.Add("visualStimulus.initialAzimuthDeg must not hold 0: the sign is the trial's side");
        }
        foreach (var item in task.AuditoryStimulus.InitialAzimuthDeg)
        {
            var read = SoundAzimuths.Parse(item);
            if (read == null) problems.Add(string.Format("auditoryStimulus.initialAzimuthDeg value {0} is neither a number nor {1}", item, SoundAzimuths.AllSpeakers));
            else if (!double.IsNaN(read.Value) && !(read.Value >= -180 && read.Value <= 180)) problems.Add(string.Format("auditoryStimulus.initialAzimuthDeg value {0} is outside [-180, 180]", read.Value));
        }
        var structure = task.TrialStructure;
        // A NaN or infinite time (YAML's .nan or .inf) would hold the trial start for ever, with no error.
        if (structure.StimulusToResponseWindowSeconds.Any(v => !(v >= 0) || double.IsInfinity(v))) problems.Add("trialStructure.stimulusToResponseWindowSeconds must each be a finite number, 0 or more");
        if (structure.ResponseWindowSeconds.Contains(null)) problems.Add("trialStructure.responseWindowSeconds must be given: this task's response window always closes");
        foreach (var window in structure.ResponseWindowSeconds)
        {
            foreach (var p in TaskBlocks.ResponseWindowProblems(window)) problems.Add("trialStructure." + p);
        }
        if (!structure.ResponseWindowAlwaysFull) problems.Add("trialStructure.responseWindowAlwaysFull must be true: this task's response window always runs in full");
        foreach (var probability in task.AutoRewardProbability) problems.AddRange(TaskBlocks.AutoRewardProblems(probability));
        foreach (var rate in task.Stimulus.RateHz)
        {
            if (!(rate > 0) || double.IsInfinity(rate)) problems.Add("stimulus.rateHz must each be a finite number above 0");
            else if (rate > 1 / AuditoryStimulusSet.PulseSeconds + 1e-9) problems.Add(string.Format("stimulus.rateHz {0} is above {1}: each pulse is {2} s, so they would overlap", rate, 1 / AuditoryStimulusSet.PulseSeconds, AuditoryStimulusSet.PulseSeconds));
        }
        // The lick quiet wait, the lab's one check (CoenRigs.Core QuietWait: finite, 0 or more, at most 10 s): a long wait and a
        // licking mouse would hold the trial start with no message.
        foreach (var seconds in structure.LickQuietSeconds)
        {
            foreach (var p in QuietWait.LickProblems(seconds)) problems.Add("trialStructure." + p);
        }
        // The condition fields' bounds (a condition's cell is not checked by pydantic before Go).
        var reward = task.Reward;
        foreach (var size in reward.SizeUl) problems.AddRange(TaskBlocks.RewardSizeProblems(size, LoadRewardLine.DefaultMaxRewardUl).Select(p => "reward." + p));
        if (task.Spouts.SingleSpoutProbability.Any(v => !(v >= 0 && v <= 1))) problems.Add("spouts.singleSpoutProbability must each be in [0, 1]");
        foreach (var probability in task.Optogenetics.LaserOnProbability) problems.AddRange(TaskBlocks.LaserOnProbabilityProblems(probability).Select(p => "optogenetics." + p));
        // The bias correction's settings (an experiment field, one value), checked off too (the curriculum may turn it on);
        // on, refused in go/no-go's one spout.
        var bias = task.Spouts.BiasCorrection;
        if (bias == null) problems.Add("spouts.biasCorrection must be given");
        else
        {
            if (bias.TrialsPerSide < 1) problems.Add("spouts.biasCorrection.trialsPerSide (" + bias.TrialsPerSide + ") must be 1 or more");
            // task.py's same rule: a side cannot drop more results than it holds.
            if (bias.TrialsDroppedAfterMove < 0 || bias.TrialsDroppedAfterMove > Math.Max(bias.TrialsPerSide, 0))
                problems.Add("spouts.biasCorrection.trialsDroppedAfterMove (" + bias.TrialsDroppedAfterMove + ") must be 0 to spouts.biasCorrection.trialsPerSide (" + bias.TrialsPerSide + ")");
            if (!(bias.Threshold > 0 && bias.Threshold <= 1)) problems.Add("spouts.biasCorrection.threshold (" + bias.Threshold + ") must be above 0 and at most 1");
            if (bias.MaxOffsetSteps < 1 || bias.MaxOffsetSteps > 10000) problems.Add("spouts.biasCorrection.maxOffsetSteps (" + bias.MaxOffsetSteps + ") must be 1 to 10000");
            // task.py's same rule: one move may not go past the furthest all moves together may take the base.
            if (bias.StepSize < 1 || bias.StepSize > Math.Max(bias.MaxOffsetSteps, 1))
                problems.Add("spouts.biasCorrection.stepSize (" + bias.StepSize + ") must be 1 to spouts.biasCorrection.maxOffsetSteps (" + bias.MaxOffsetSteps + ")");
            // task.py's same rules: the carried offset is within the cap, and only carried with the correction on.
            if (Math.Abs((long)bias.StartOffsetSteps) > bias.MaxOffsetSteps)
                problems.Add("spouts.biasCorrection.startOffsetSteps (" + bias.StartOffsetSteps + ") must be within spouts.biasCorrection.maxOffsetSteps (" + bias.MaxOffsetSteps + ") either way");
            if (bias.StartOffsetSteps != 0 && !bias.Enabled)
                problems.Add("spouts.biasCorrection.startOffsetSteps (" + bias.StartOffsetSteps + ") must be 0 with spouts.biasCorrection.enabled off");
            if (bias.Enabled && task.TaskType == TaskType.DiscriminationGoNoGo) problems.Add("spouts.biasCorrection.enabled is for two spouts: discriminationGoNoGo uses the left spout alone");
        }

        // The rules between fields, on one combination's values (each list its one entry): with several entries each
        // combination is checked on its own (CheckTask).
        if (lists.Any(l => l.Value.Count != 1) || levels.Count != 1) return;
        // A random probe is never auto-rewarded (New), so with penaliseRandomProbes its miss is penalised whatever
        // autoRewardProbability says (TrialRow.Penalised); a combination carries its condition's target.
        bool probeMisses = task.Target == ConditionTarget.Random && task.PenaliseRandomProbes[0];
        problems.AddRange(Penalties.Problems((task.TaskType != TaskType.DiscriminationGoNoGo && task.AutoRewardProbability[0] < 1) || probeMisses, miss != null));
        // Each sound azimuth's nearest speaker, at auditoryStimulus.initialElevationDeg, on its side (0: any); "all" needs speakers.
        bool sounding = !double.IsNaN(levels[0]);
        var elevation = task.AuditoryStimulus.InitialElevationDeg[0];
        var azimuth = SoundAzimuths.Parse(task.AuditoryStimulus.InitialAzimuthDeg[0]);
        if (sounding && azimuth != null && elevation >= -90 && elevation <= 90)
        {
            if (double.IsNaN(azimuth.Value))
            {
                if (speakers == null || speakers.Speakers == null || speakers.Speakers.Count == 0) problems.Add("rig.yml has no speakerArray.speakers to play auditoryStimulus.initialAzimuthDeg all on");
            }
            else if (azimuth.Value != 0 && azimuth.Value >= -180 && azimuth.Value <= 180)
            {
                var speaker = SoundAzimuths.NearestSpeaker(speakers, azimuth.Value, elevation);
                if (azimuth.Value > 0 ? speaker.Value.Position.Azimuth <= 0 : speaker.Value.Position.Azimuth >= 0)
                {
                    problems.Add(string.Format("rig.yml's speaker nearest azimuth {0} (elevation {1}) is '{2}', not on the {3}", azimuth.Value, elevation, speaker.Key, azimuth.Value > 0 ? "right" : "left"));
                }
            }
        }
        // The lab's blocks, checked by their one C# check each (CoenRigs.Trials TaskBlocks, QuietWait).
        foreach (var p in TaskBlocks.ItiProblems(structure.ItiMinSeconds[0], structure.ItiMaxSeconds[0])) problems.Add("trialStructure." + p);
        // The wheel quiet wait (QuietWait: finite, 0 or more, at most 10 s and 20 cm, the wheel's distance 0 no movement at all).
        foreach (var p in QuietWait.WheelProblems(structure.WheelQuietSeconds[0], structure.WheelQuietCm[0])) problems.Add("trialStructure." + p);
        // The lab's stimulus off and spouts blocks, by their one C# check each (CoenRigs.Trials StimulusTiming, Spouts): as
        // StimulusTiming's stimulusToEarliestOutcomeSeconds (where the outcome to next interval starts counting) the trial's
        // end, the response window's (TrialEndSeconds); the shortest outcome to next interval 0 (MinOutcomeToItiSeconds). The
        // spouts' check keeps the window's opening: the spouts must be in when a lick first counts.
        var opening = structure.StimulusToResponseWindowSeconds[0];
        var responseEnd = opening + (structure.ResponseWindowSeconds[0] ?? double.PositiveInfinity);
        problems.AddRange(StimulusTiming.Problems(task.Stimulus.DurationSeconds[0], task.Stimulus.ResponseToStimulusOffSeconds[0], structure.ItiMinSeconds[0], responseEnd,
            TrialEndSeconds(structure), MinOutcomeToItiSeconds));
        problems.AddRange(LabSpouts.Problems(task.Spouts.StimulusToSpoutsInSeconds[0], task.Spouts.AlwaysIn[0], task.Spouts.RewardConsumptionSeconds[0], structure.ItiMinSeconds[0], opening));
        // Each RewardValve piece refuses a reward over MaxRewardUl when it plans it, mid-experiment (task.py's same rule).
        problems.AddRange(TaskBlocks.LargeRewardProblems(reward.SizeUl[0], reward.LargeMultiplier[0], reward.LargeProbability[0], LoadRewardLine.DefaultMaxRewardUl).Select(p => "reward." + p));
    }

    /// <summary>The next trial, after the last one's row (its outcome and choice; null before the first).</summary>
    public Trial Next(TrialRow lastRow)
    {
        Trial trial;
        if (last != null && lastRow != null && ShouldRepeat(lastRow.outcome, lastRow.choice))
        {
            trial = last.Clone();
            trial.repeatCount = last.repeatCount + 1;
            if (trial.laserOn)   // a repeat never has the laser on
            {
                trial.laserOn = false;
                trial.laserPowerMw = 0;
            }
        }
        else
        {
            trial = New();
        }
        trial.trialNumber = ++drawn;
        // Every trial, a repeat too, draws its own interval.
        var structure = trial.values.TrialStructure;
        trial.itiSeconds = Uniform(structure.ItiMinSeconds[0], structure.ItiMaxSeconds[0]);
        last = trial;
        return trial;
    }

    // The repeat rule is the repeated trial's combination's (repeats.maxRepeats, repeats.repeatOn). A probe (outcome probe,
    // whatever the choice) repeats only on noResponse after a miss; notCorrect on a probe is refused at Go. A withheld noGo
    // is correct, never a repeat. An auto trial (auto-reward, no choice, outcome auto) never repeats: it is neither a noResponse nor a notCorrect.
    bool ShouldRepeat(string outcome, string choice)
    {
        var repeats = last.values.Repeats;
        if (last.repeatCount >= repeats.MaxRepeats) return false;
        switch (repeats.RepeatOn)
        {
            case RepeatOn.NotCorrect: return outcome != TrialOutcomes.Correct && outcome != TrialOutcomes.Probe && outcome != TrialOutcomes.Auto;
            case RepeatOn.NoResponse: return outcome == TrialOutcomes.NoResponse || (outcome == TrialOutcomes.Probe && choice == Choice.NoResponse);
            default: return false;
        }
    }

    Trial New()
    {
        // The condition by weight, then one of its combinations (every list pick), whose values the trial draws from.
        int index = WeightedCondition();
        var condition = conditions[index];
        var trial = new Trial();
        var combination = condition.Combinations[condition.Combinations.Count == 1 ? 0 : random.Next(condition.Combinations.Count)];
        trial.trialCombinationId = combination.Id;
        var p = trial.values = combination.Task;
        trial.trialConditionId = index;
        trial.trialType = condition.TrialType;
        trial.autoReward = random.NextDouble() < p.AutoRewardProbability[0];
        var singleDrawn = random.NextDouble() < p.Spouts.SingleSpoutProbability[0];
        var large = random.NextDouble() < p.Reward.LargeProbability[0];
        var size = p.Reward.SizeUl[0];
        trial.rewardOfferedUl = large ? size * p.Reward.LargeMultiplier[0] : size;
        trial.DrawVisualPhase(random);

        // The grating: the combination's contrast and initial azimuth (each list one entry), shown where the contrast is above 0
        // (0: a grey screen, logged at NaN, NaN; the renderer's start at 0, 0 under contrast 0).
        var visual = p.VisualStimulus;
        double contrast = visual.InitialContrast[0];
        double azimuth = visual.InitialAzimuthDeg[0];
        trial.visualInitialAzimuthDeg = double.NaN;
        if (contrast > 0)
        {
            trial.visualInitialAzimuthDeg = azimuth;
            trial.gratingAzimuthDeg = azimuth;
            trial.visualInitialContrast = contrast;
        }
        // The sound: at its level (mute: none, NaN) on the speaker nearest an initial azimuth at auditoryStimulus.initialElevationDeg,
        // or on every speaker at "all" (logged at azimuth and elevation NaN, with its level).
        var sound = p.AuditoryStimulus;
        double soundAzimuth = SoundAzimuths.Parse(sound.InitialAzimuthDeg[0]).Value;   // checked at Go
        trial.auditoryInitialLevelDbfs = SoundLevels.Parse(sound.InitialLevelDbfs[0]);
        bool sounding = !double.IsNaN(trial.auditoryInitialLevelDbfs);
        if (sounding && double.IsNaN(soundAzimuth))
        {
            trial.speakerChannel = SoundAzimuths.AllSpeakersChannel;
            trial.auditoryInitialAzimuthDeg = double.NaN;
            trial.auditoryInitialElevationDeg = double.NaN;
        }
        else if (sounding)
        {
            var speaker = SoundAzimuths.NearestSpeaker(speakers, soundAzimuth, sound.InitialElevationDeg[0]).Value;
            trial.speakerChannel = speaker.Channel;
            trial.auditoryInitialAzimuthDeg = speaker.Position.Azimuth;
            trial.auditoryInitialElevationDeg = speaker.Position.Elevation;
        }
        else
        {
            trial.speakerChannel = -1;
            trial.auditoryInitialAzimuthDeg = double.NaN;
            trial.auditoryInitialElevationDeg = double.NaN;
        }

        // The target: a side (the grating's or the sound's picked azimuth's, or named), a go/no-go role, or a probe (each
        // condition sets it, checked at Go).
        switch (p.Target.Value)
        {
            case ConditionTarget.VisualSide: trial.target = azimuth > 0 ? TargetWords.Right : TargetWords.Left; break;
            case ConditionTarget.AuditorySide: trial.target = soundAzimuth > 0 ? TargetWords.Right : TargetWords.Left; break;
            case ConditionTarget.Left: trial.target = TargetWords.Left; break;
            case ConditionTarget.Right: trial.target = TargetWords.Right; break;
            case ConditionTarget.Go: trial.target = TargetWords.Go; break;
            case ConditionTarget.NoGo: trial.target = TargetWords.NoGo; break;
            case ConditionTarget.NoReward: trial.target = TargetWords.NoReward; break;
            default: trial.target = TargetWords.Random; break;
        }
        if (task.TaskType == TaskType.DiscriminationGoNoGo)
        {
            // One spout, the left. Lick on go, withhold on noGo; a noReward trial is a probe, never rewarded or penalised
            // (Song et al. 2017).
            if (trial.target != TargetWords.Go)
            {
                trial.autoReward = false;   // auto-reward only on a go trial
                trial.rewardOfferedUl = 0;  // no reward on offer: a withheld noGo is correct, unrewarded
            }
        }
        else if (trial.target == TargetWords.NoReward)
        {
            // A probe with nothing on offer (localization, discriminationLeftRight): both spouts in, never rewarded or penalised.
            trial.autoReward = false;
            trial.rewardOfferedUl = 0;
        }
        if (trial.target == TargetWords.Random)
        {
            // No right answer: a random-reward probe. Both spouts move in, and a coin drawn
            // now, from the seeded stream, decides a choice at either: heads rewarded at that spout, tails unrewarded. Only
            // with penaliseRandomProbes (default false) is tails penalised as an incorrect choice and a miss not
            // auto-rewarded as penalty.noResponse (TrialRow.Penalised); otherwise neither costs anything. Its rewardOfferedUl is kept, heads or tails. It never repeats.
            trial.autoReward = false;
            trial.probeHeads = random.NextDouble() < 0.5;
        }
        // Only the target's spout comes in: always in go/no-go (the left), else on a scored trial whose spouts move, by the draw.
        trial.singleSpoutOffered = task.TaskType == TaskType.DiscriminationGoNoGo || (trial.target != TargetWords.Random && trial.target != TargetWords.NoReward && !trial.SpoutsAlwaysIn && singleDrawn);

        // The laser by the experiment's device (OptoExperiment.Draw: none leaves the random stream untouched); drawn + 1: this
        // trial's number, which Next sets once it is drawn.
        opto.Draw(random, drawn + 1, p.Optogenetics, out trial.laserCondition, out trial.laserPointsMm, out trial.laserOn, out trial.laserPowerMw);
        // Drawn last, so adding it changed no earlier draw; a repeat plays the waveform of the trial it repeats.
        trial.auditorySoundFileIndex = random.Next(AuditoryStimulusSet.WaveformCount);
        return trial;
    }

    /// <summary>The highest stimulus level the conditions can draw: the highest auditoryStimulus.initialLevelDbfs of any combination
    /// of a condition with a weight above 0 (NaN when all are mute), and where it is, for the stimulus set's peak check at Go
    /// (LevelAuditoryStimulusSet).</summary>
    public MaxSoundLevel MaxStimulusLevel()
    {
        return MaxSoundLevel.Of(conditions, t => t.AuditoryStimulus.InitialLevelDbfs[0]);
    }

    IEnumerable<UclOpenCoenDomeDecisionMakingTaskParameters> Drawn()
    {
        return conditions.Where(c => c.Weight > 0).SelectMany(c => c.Combinations).Select(m => m.Task);
    }

    /// <summary>Every stimulus.rateHz the weighted conditions can draw, for the stimulus set's peak check.</summary>
    public double[] StimulusRatesHz() { return Drawn().Select(t => t.Stimulus.RateHz[0]).Distinct().ToArray(); }

    /// <summary>The highest penalty level the conditions can draw (penalty.incorrect.sound.levelDbfs and
    /// penalty.noResponse.sound.levelDbfs, none when null), for PlayPenaltySound's buffer at Go.</summary>
    public MaxSoundLevel MaxPenaltyLevel()
    {
        return MaxSoundLevel.Of(conditions, t => t.Penalty.Incorrect.Sound.LevelDbfs[0], t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Sound.LevelDbfs[0]);
    }

    /// <summary>The penalty flashes the weighted conditions can draw (CoenRigs.Trials PenaltyFlashRules), for PlayPenaltyFlash's check at Go.</summary>
    public PenaltyFlashRules PenaltyFlashes()
    {
        return PenaltyFlashRules.Of(conditions, t => TrialRow.Cost(PenaltyKind.Incorrect, t), t => t.Penalty.NoResponse == null ? null : TrialRow.Cost(PenaltyKind.NoResponse, t));
    }

    int WeightedCondition()
    {
        int draw = random.Next(conditions.Sum(c => c.Weight));
        for (int i = 0; i < conditions.Count; i++)
        {
            draw -= conditions[i].Weight;
            if (draw < 0) return i;
        }
        throw new InvalidOperationException("No trial condition drawn.");
    }

    double Uniform(double low, double high)
    {
        return low + random.NextDouble() * (high - low);
    }
}

/// <summary>The response as it stands after a lick: where the net licks (left +1, right -1) have moved the grating.</summary>
public class DecisionUpdate
{
    public double GratingAzimuthDeg;
}

/// <summary>A trial's outcome (lib-coen-rigs' TrialOutcome: its row, the reward, the penalty sound at the trial's level and
/// the penalty flash, the timeout) and, by its reward, the spouts it moves (ISpoutOutcome).</summary>
public class TrialOutcome : CoenRigs.Trials.TrialOutcome<TrialRow>
{
    TrialOutcome(TrialRow row, string instance, double penaltyLevelDbfs, double penaltyFlashRateHz) : base(row, instance, penaltyLevelDbfs, penaltyFlashRateHz) { }

    /// <summary>The spouts' bias move this outcome sets off (TrialRules' bias correction), or null; the next trial carries it (Trial.BiasMove).</summary>
    public SpoutMove BiasMove { get; set; }

    /// <summary>The row's rewarded (TrialRow.Rewarded) is the reward: rewardOfferedUl at the target's spout
    /// (discriminationGoNoGo's: the left), a random trial's at the spout chosen, the other spout drawn back, the next interval
    /// from the trial's end, the response window's (both out spouts.rewardConsumptionSeconds into it). Anything else draws both back, with the penalty sound, flash and timeout of its kind
    /// if it was penalised (TrialRow.Cost: a miss's penalty.noResponse, else penalty.incorrect). A trial whose spouts are
    /// always in leaves them where they are (CoenRigs.Trials SpoutCommands).</summary>
    public static TrialOutcome At(string choice, Trial trial, TrialTimes times)
    {
        var outcome = TrialRow.Outcome(choice, trial);
        var penalised = TrialRow.Penalised(outcome, choice, trial);
        // Resolved once, for the row's timeout and flash and the sound's level alike; nothing when not penalised (a
        // discriminationGoNoGo miss has no penalty.noResponse to resolve).
        var cost = penalised ? TrialRow.Cost(choice == Choice.NoResponse ? PenaltyKind.NoResponse : PenaltyKind.Incorrect, trial.values) : null;
        var row = TrialRow.Build(choice, trial, times, cost);
        // The valve's instance as rig.yml's wiring names it; go is answered at the left spout.
        var instance = (trial.target == TargetWords.Random ? row.choice : trial.target) == Choice.Right ? "right" : "left";
        return cost == null ? new TrialOutcome(row, instance, double.NaN, CoenRigs.Trials.PenaltyFlash.DefaultRateHz) : new TrialOutcome(row, instance, cost.LevelDbfs, cost.Flash.RateHz);
    }
}

/// <summary>
/// Decision-making's part of each trial, which lib-coen-rigs' TrialLoop runs (the interval, the quiet waits, the lead,
/// the laser, the response window and the timeout are the loop's): the draw (TrialDraw), each trial's timing from the
/// task file, and the response rule. In the response window, stimulusToResponseWindowSeconds after the stimulus for responseWindowSeconds,
/// each lick adds 1 (left) or -1 (right) to the decision variable, which moves the grating azimuthShiftPerLickDeg per lick from
/// its drawn azimuth; the choice is left once it reaches thresholdLicks, right once it reaches -thresholdLicks, else
/// noResponse at the window's end. A lick before the window is not counted. In discriminationGoNoGo only the left
/// spout counts, and the choice is go once its licks reach thresholdLicks. The answer is the trial's target (TrialDraw).
/// </summary>
public class TrialRules : ITrialRules<Trial, DecisionUpdate, TrialOutcome>, IOptoRules
{
    readonly UclOpenCoenDomeDecisionMakingTaskParameters task;
    readonly TrialDraw draw;
    // The bias correction's last trialsPerSide counted results of left-target and of right-target trials, and the carried offset plus its moves.
    readonly Queue<bool> biasLeft = new Queue<bool>();
    readonly Queue<bool> biasRight = new Queue<bool>();
    int biasSteps;
    int decision;   // the running trial's net licks in its window: +1 each left, -1 each right

    /// <summary>The rules for a task file's text on these speakers, its optogenetics the lab's experiment
    /// <paramref name="optogenetics"/> builds (TrialDraw); throws naming every problem.</summary>
    public TrialRules(string taskText, EqualisedSpeakerArray speakers, Func<TaskParameters, IList<BuiltTrialCondition>, OptoExperiment> optogenetics)
    {
        draw = new TrialDraw(taskText, speakers, optogenetics);
        task = draw.Task;
        if (task.Spouts.BiasCorrection.Enabled) biasSteps = task.Spouts.BiasCorrection.StartOffsetSteps;
    }

    /// <summary>The move of the offset carried from the mouse's previous bias-corrected run (spouts.biasCorrection.startOffsetSteps),
    /// or null (bias correction off, or 0): sent to LickSpoutStage.Moves once, as the experiment starts, before the first trial.</summary>
    public SpoutMove StartMove
    {
        get
        {
            var bias = task.Spouts.BiasCorrection;
            return bias.Enabled && bias.StartOffsetSteps != 0 ? new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = bias.StartOffsetSteps } : null;
        }
    }

    /// <summary>The rules for a task file's text on a rig (its speakers and Zapit) with the experiment's Zapit bank (null for
    /// none) and whether ZapitDaq opened at launch (ConnectOptoForTask's ZapitRig): CoenRigs.Opto OptoExperiment's rules, the
    /// device the experiment's. Throws naming every problem.</summary>
    public static TrialRules Create(string taskText, LabRig rig, ZapitBank bank, bool zapitDaqOpen)
    {
        return new TrialRules(taskText, rig.SpeakerArray,
            (task, conditions) => OptoExperiment.Create(task, conditions, rig, bank, zapitDaqOpen));
    }

    /// <summary>The experiment's laser timing (OptoExperiment.Laser), null with no device.</summary>
    public LaserTiming Laser { get { return draw.Opto.Laser; } }

    /// <summary>The experiment's opto device: OptoTrials gives these rules to its trials, RunTrials (ZapitOpto) its loop.</summary>
    public CoenRigs.Trials.OptoDevice OptoDevice { get { return draw.Opto.Device; } }

    /// <summary>The ZapitTrigger line's pulse width OptoTrials writes at Go (OptoExperiment.TriggerPulseWidthMs), 0 when the line is unused.</summary>
    public int TriggerPulseWidthMs { get { return draw.Opto.TriggerPulseWidthMs; } }

    /// <summary>What Go lets through but the person should know ("" for none), OptoExperiment's: CheckTaskAtGo writes it to standard error.</summary>
    public string Warning { get { return draw.Opto.Warning; } }

    /// <summary>The seed every draw of the experiment follows from (TrialDraw.Seed), logged once as an RngSeed event at trial 1's start.</summary>
    public int Seed { get { return draw.Seed; } }

    /// <summary>The stage as code-version (S03A-k7f2) from the task file's curriculum, which the check has found well formed.</summary>
    public string CurriculumStage { get { return task.Curriculum.Code + "-" + task.Curriculum.Version; } }

    /// <summary>The highest sound level the task's conditions can draw (TrialDraw.MaxStimulusLevel), for the stimulus set's peak check.</summary>
    public MaxSoundLevel MaxStimulusLevel { get { return draw.MaxStimulusLevel(); } }

    /// <summary>Every stimulus.rateHz the conditions can draw: the periods the stimulus set's peak check builds.</summary>
    public double[] StimulusRatesHz { get { return draw.StimulusRatesHz(); } }

    /// <summary>The highest penalty level the conditions can draw (NaN when all are mute): lib-coen-rigs' PlayPenaltySound
    /// lays out its buffer at it at Go and plays each penalised trial's level from it.</summary>
    public double MaxPenaltyLevelDbfs { get { return draw.MaxPenaltyLevel().LevelDbfs; } }

    /// <summary>The penalty flashes the conditions can draw (TrialDraw.PenaltyFlashes): lib-coen-rigs' PlayPenaltyFlash checks
    /// them at Go against the penalty sound's length.</summary>
    public PenaltyFlashRules PenaltyFlashes { get { return draw.PenaltyFlashes(); } }

    /// <summary>Settings_Combinations' text (CoenRigs.Trials TrialConditions.CombinationsJson): every combination built at Go, each a row the trial
    /// log's trialCombinationId names; logged by CoenRigs.Opto ConditionedTaskLogsOpto in the Logging group.</summary>
    public string CombinationsJson { get { return TrialConditions.CombinationsJson(draw.Task, draw.Conditions, TrialDraw.Schema); } }

    public Trial Draw(TrialOutcome previous)
    {
        var trial = draw.Next(previous == null ? null : previous.Row.Value);
        trial.BiasMove = previous == null ? null : previous.BiasMove;
        return trial;
    }

    public TrialTiming Timing(Trial trial)
    {
        var structure = trial.values.TrialStructure;
        var spouts = trial.values.Spouts;
        return new TrialTiming
        {
            ItiSeconds = trial.itiSeconds,
            LaserToStimulusSeconds = trial.values.Optogenetics.LaserToStimulusSeconds[0],   // its lead in every experiment, so timing never reveals Zapit
            LickQuietSeconds = structure.LickQuietSeconds[0],
            WheelQuietSeconds = structure.WheelQuietSeconds[0],
            WheelQuietCm = structure.WheelQuietCm[0],
            Laser = trial.laserCondition > 0,                                    // every trial of an optogenetics experiment, laser on or off
            ResponseDelaySeconds = structure.StimulusToResponseWindowSeconds[0],
            ResponseWindowSeconds = structure.ResponseWindowSeconds[0].Value,  // never null: the Go check refuses it
            ResponseWindowAlwaysFull = structure.ResponseWindowAlwaysFull,     // always true: a lick gives the outcome, the trial ends at the window's end
            // The stimulus off (the StimulusOff event: the grating hidden, the sound stopped) and the spouts' SpoutsIn and SpoutsOut cues.
            StimulusDurationSeconds = trial.values.Stimulus.DurationSeconds[0] ?? double.NaN,
            ResponseToStimulusOffSeconds = trial.values.Stimulus.ResponseToStimulusOffSeconds[0],
            Cues = LabSpouts.Cues(spouts.StimulusToSpoutsInSeconds[0], spouts.AlwaysIn[0], spouts.RewardConsumptionSeconds[0]),
        };
    }

    public void Start(Trial trial, TrialTimes times, double wheelCm)
    {
    }

    public void Stimulus(Trial trial, TrialTimes times, ICollection<DecisionUpdate> updates)
    {
        decision = 0;
        updates.Add(Update(trial));
    }

    public TrialOutcome Tick(Trial trial, TrialTimes times, ICollection<DecisionUpdate> updates)
    {
        return null;
    }

    public TrialOutcome Lick(Trial trial, int spout, TrialTimes times, ICollection<DecisionUpdate> updates)
    {
        if (!times.Responding) return null;
        bool goNoGo = task.TaskType == TaskType.DiscriminationGoNoGo;
        if (goNoGo && spout != 0) return null;   // one spout, the left
        decision += spout == 0 ? 1 : -1;
        updates.Add(Update(trial));
        var threshold = trial.values.Response.ThresholdLicks[0];
        if (decision >= threshold) return Outcome(trial, goNoGo ? Choice.Go : Choice.Left, times);
        if (decision <= -threshold) return Outcome(trial, Choice.Right, times);
        return null;
    }

    public TrialOutcome Wheel(Trial trial, double cm, TrialTimes times, ICollection<DecisionUpdate> updates)
    {
        return null;
    }

    public TrialOutcome ResponseEnd(Trial trial, TrialTimes times)
    {
        return Outcome(trial, Choice.NoResponse, times);
    }

    DecisionUpdate Update(Trial trial)
    {
        return new DecisionUpdate { GratingAzimuthDeg = decision * trial.values.Response.AzimuthShiftPerLickDeg[0] + trial.gratingAzimuthDeg };
    }

    TrialOutcome Outcome(Trial trial, string choice, TrialTimes times)
    {
        var outcome = TrialOutcome.At(choice, trial, times);
        if (task.Spouts.BiasCorrection.Enabled) outcome.BiasMove = CorrectBias(outcome.Row.Value);
        return outcome;
    }

    /// <summary>Whether the bias correction counts a finished trial: a left or right target (a right answer to give, so never a
    /// probe), both spouts offered, a left or right choice, the laser off. A repeat counts as a new draw does.</summary>
    internal static bool CountsForBias(TrialRow row)
    {
        return (row.target == TargetWords.Left || row.target == TargetWords.Right)
            && !row.singleSpoutOffered
            && (row.choice == Choice.Left || row.choice == Choice.Right)
            && row.laserPowerMw == 0;
    }

    /// <summary>The bias correction (spouts.biasCorrection) after a finished trial: the row's biasCorrectionSteps is the carried
    /// offset (startOffsetSteps) plus the moves before its own. Once both sides hold trialsPerSide counted results, the left fraction correct less the right's
    /// above threshold moves the base stepSize motor steps toward the mouse's left (+ on BaseTransverse), below minus threshold toward
    /// its right, the carried offset and moves never past maxOffsetSteps in all either way; after a move each side drops its trialsDroppedAfterMove oldest
    /// results (0: none, so the next counted response can move again; trialsPerSide: both empty), so the next move needs that
    /// many new counted results a side; with no move (the gap within threshold, or at maxOffsetSteps) nothing is dropped.
    /// Returns the move, or null.</summary>
    internal SpoutMove CorrectBias(TrialRow row)
    {
        var settings = task.Spouts.BiasCorrection;
        row.biasCorrectionSteps = biasSteps;
        if (!CountsForBias(row)) return null;
        var side = row.target == TargetWords.Left ? biasLeft : biasRight;
        side.Enqueue(row.choice == row.target);
        if (side.Count > settings.TrialsPerSide) side.Dequeue();
        if (biasLeft.Count < settings.TrialsPerSide || biasRight.Count < settings.TrialsPerSide) return null;
        // A difference of exactly threshold never moves: the tolerance keeps rounding (0.8 - 0.5 > 0.3) from deciding it.
        var bias = FractionCorrect(biasLeft) - FractionCorrect(biasRight);
        var wanted = bias > settings.Threshold + 1e-9 ? settings.StepSize : bias < -settings.Threshold - 1e-9 ? -settings.StepSize : 0;
        var moved = Math.Max(-settings.MaxOffsetSteps, Math.Min(settings.MaxOffsetSteps, biasSteps + wanted)) - biasSteps;
        if (moved == 0) return null;
        biasSteps += moved;
        for (int i = 0; i < settings.TrialsDroppedAfterMove && biasLeft.Count > 0; i++) biasLeft.Dequeue();
        for (int i = 0; i < settings.TrialsDroppedAfterMove && biasRight.Count > 0; i++) biasRight.Dequeue();
        return new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = moved };
    }

    static double FractionCorrect(Queue<bool> results)
    {
        return results.Count(correct => correct) / (double)results.Count;
    }
}

[Combinator]
[Description("Runs the trials (lib-coen-rigs TrialLoop on TrialRules, on its device through CoenRigs.Opto ZapitOpto). Inputs: the rules, the Harp clock, the wheel in cm, the left and right lick states and ZapitDaq's events (Zapit.Events).")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class RunTrials
{
    public IObservable<TrialEvent<Trial, DecisionUpdate, TrialOutcome>> Process(IObservable<TrialRules> rules, IObservable<double> clock,
        IObservable<double> wheelCm, IObservable<bool> lickLeft, IObservable<bool> lickRight, IObservable<ZapitDaqEvent> zapitEvents)
    {
        return ZapitOpto.Observe<Trial, DecisionUpdate, TrialOutcome>(rules, clock, new[] { lickLeft, lickRight }, zapitEvents, wheelCm);
    }
}
