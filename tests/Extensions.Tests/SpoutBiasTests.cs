using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Devices;
using CoenRigs.Trials;
using System;
using System.Collections.Generic;
using System.Linq;
using UclOpenCoenDomeDecisionMakingTask;
using Event = CoenRigs.Trials.TrialEvent<global::Trial, global::DecisionUpdate, global::TrialOutcome>;

/// <summary>The spouts' bias correction (spouts.biasCorrection, TrialRules): refused where it cannot run, inert when off,
/// and when on each outcome's move, each row's biasCorrectionSteps and when main.bonsai sends the move (the next Iti event).</summary>
[TestClass]
public class SpoutBiasTests
{
    // trialsDroppedAfterMove trialsPerSide unless given: both sides start again from empty after a move; stepSize 50 unless
    // given (the files' is 300).
    static void On(UclOpenCoenDomeDecisionMakingTaskParameters task, int trialsPerSide, int maxOffsetSteps, int dropped = -1, int stepSize = 50)
    {
        var bias = task.Spouts.BiasCorrection;
        bias.Enabled = true;
        bias.TrialsPerSide = trialsPerSide;
        bias.TrialsDroppedAfterMove = dropped < 0 ? trialsPerSide : dropped;
        bias.StepSize = stepSize;
        bias.Threshold = 0.3;
        bias.MaxOffsetSteps = maxOffsetSteps;
    }

    static TrialRow Row(string target, string choice)
    {
        return new TrialRow { target = target, choice = choice };
    }

    static SpoutMove Respond(TrialRules rules, string target, string choice)
    {
        return rules.CorrectBias(Row(target, choice));
    }

    // The sum of the moves so far, as the next row's biasCorrectionSteps: an uncounted row changes nothing.
    static int Steps(TrialRules rules)
    {
        var row = Row(TargetWords.NoReward, Choice.NoResponse);
        rules.CorrectBias(row);
        return row.biasCorrectionSteps;
    }

    // A mouse that answers every trial at the left spout just after its response window opens: every left trial
    // correct (rewarded), every right trial incorrect (unrewarded).
    static Harness LeftLicker(TrialRules rules, double seconds)
    {
        var run = new Harness(rules);
        var seen = 0;   // events already looked at: a search of them all at every tick made these tests minutes long
        while (run.Now < seconds)
        {
            run.RunTo(run.Now + 0.001);
            for (; seen < run.Events.Count; seen++)
            {
                if (run.Events[seen].Kind != TrialEventKind.Stimulus) continue;
                var trial = run.Events[seen].Trial;
                var at = Math.Round((run.Events[seen].Seconds + trial.values.TrialStructure.StimulusToResponseWindowSeconds[0] + 0.1) * 1000) / 1000.0;
                run.At(at, h => { for (int i = 0; i < trial.values.Response.ThresholdLicks[0]; i++) h.Lick(0); });
            }
        }
        return run;
    }

    // The events main.bonsai sends a move at (BiasMoves: each Iti event whose Trial.BiasMove is set).
    static List<Event> Sent(Harness run)
    {
        return run.Of(TrialEventKind.Iti).Where(e => e.Trial.BiasMove != null).ToList();
    }

    [TestMethod]
    public void ItsSettingsAreRefusedOutsideTheirBoundsAtGo()
    {
        // Checked with the correction off too: the curriculum may turn it on.
        var task = Fixture.Task("task-discrimination-left-right.yml", 4);
        var bias = task.Spouts.BiasCorrection;
        bias.TrialsPerSide = 0;
        bias.Threshold = 1.5;
        bias.MaxOffsetSteps = 0;
        var refusal = Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers()));
        StringAssert.Contains(refusal, "spouts.biasCorrection.trialsPerSide (0) must be 1 or more");
        StringAssert.Contains(refusal, "spouts.biasCorrection.threshold (1.5) must be above 0 and at most 1");
        StringAssert.Contains(refusal, "spouts.biasCorrection.maxOffsetSteps (0) must be 1 to 10000");
        task = Fixture.Task("task-discrimination-left-right.yml", 4);
        task.Spouts.BiasCorrection.MaxOffsetSteps = 10001;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "spouts.biasCorrection.maxOffsetSteps (10001) must be 1 to 10000");
        task = Fixture.Task("task-discrimination-left-right.yml", 4);
        task.Spouts.BiasCorrection.MaxOffsetSteps = 10000;
        Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "maxOffsetSteps 10000");
        task = Fixture.Task("task-discrimination-left-right.yml", 4);
        task.Spouts.BiasCorrection.Threshold = 0;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "spouts.biasCorrection.threshold (0) must be above 0 and at most 1");
    }

    [TestMethod]
    public void TheFilesDefaultsAreOnWithTwoSpoutsAndPassGo()
    {
        // The person's choice (29 Nov 2026): 10 a side, 3 dropped after a move, 300 steps, 0.3, 10000 at most; on in the two-spout
        // tasks, off in go/no-go (one spout), and the model's own default off.
        Assert.IsFalse(new BiasCorrection().Enabled, "the model's default");
        foreach (var file in new[] { "task-localization.yml", "task-discrimination-left-right.yml", "task-discrimination-go-no-go.yml" })
        {
            var task = Fixture.Task(file, 4);
            var bias = task.Spouts.BiasCorrection;
            Assert.AreEqual(file != "task-discrimination-go-no-go.yml", bias.Enabled, file + ": on with two spouts");
            Assert.AreEqual(10, bias.TrialsPerSide, file);
            Assert.AreEqual(3, bias.TrialsDroppedAfterMove, file);
            Assert.AreEqual(300, bias.StepSize, file);
            Assert.AreEqual(0.3, bias.Threshold, file);
            Assert.AreEqual(10000, bias.MaxOffsetSteps, file);
            Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), file + ": the files' defaults");
        }
    }

    [TestMethod]
    public void TheLeftRightFilesDefaultsStepTheSpoutsToALeftLickersLeft()
    {
        // Rules.Make's left-right file, bias as written: once 10 a side are counted, 300-step moves toward the mouse's left.
        var run = LeftLicker(Rules.Make(), 1500);
        var made = run.Outcomes.Where(o => o.BiasMove != null).Select(o => o.BiasMove).ToList();
        Assert.IsTrue(made.Count > 1, "moves");
        Assert.IsTrue(made.All(m => m.Axis == SpoutAxis.BaseTransverse && m.Steps == 300), "300 steps each, toward the left");
        CollectionAssert.AreEqual(made, Sent(run).Select(e => e.Trial.BiasMove).ToList());
    }

    [DataTestMethod]
    [DataRow(0, 500)]
    [DataRow(-5, 500)]
    [DataRow(101, 100)]
    [DataRow(501, 500)]
    public void AStepBelow1OrPastMaxOffsetIsRefusedAtGo(int stepSize, int maxOffsetSteps)
    {
        var task = Fixture.Task("task-discrimination-left-right.yml", 4);
        task.Spouts.BiasCorrection.StepSize = stepSize;
        task.Spouts.BiasCorrection.MaxOffsetSteps = maxOffsetSteps;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())),
            "spouts.biasCorrection.stepSize (" + stepSize + ") must be 1 to spouts.biasCorrection.maxOffsetSteps (" + maxOffsetSteps + ")");
        foreach (var fine in new[] { 1, 30, maxOffsetSteps })
        {
            task = Fixture.Task("task-discrimination-left-right.yml", 4);
            task.Spouts.BiasCorrection.StepSize = fine;
            task.Spouts.BiasCorrection.MaxOffsetSteps = maxOffsetSteps;
            Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "stepSize " + fine);
        }
    }

    [TestMethod]
    public void TheTasksStepSizeIsEachMoveHeldToMaxOffset()
    {
        // stepSize 30, maxOffsetSteps 100, nothing dropped: 30, 60, 90, then held to 100 (+10), then nothing.
        var bias = Rules.Make(t => On(t, 3, 100, 0, 30));
        for (int i = 0; i < 3; i++) Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left));
        for (int i = 0; i < 2; i++) Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        foreach (var expected in new[] { 30, 30, 30, 10 })
        {
            var move = Respond(bias, TargetWords.Right, Choice.Left);
            Assert.IsTrue(move.Axis == SpoutAxis.BaseTransverse && move.Steps == expected, "a move of " + expected);
        }
        Assert.AreEqual(100, Steps(bias));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left), "at maxOffsetSteps");
        Assert.AreEqual(100, Steps(bias));
        // Back the other way, 30 a move: the left turns all wrong (no gap past threshold toward the left at the cap), then
        // one right-correct response (left 0/3, right 1/3).
        for (int i = 0; i < 3; i++) Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Right));
        Assert.AreEqual(-30, Respond(bias, TargetWords.Right, Choice.Right).Steps);
        Assert.AreEqual(70, Steps(bias));
    }

    [DataTestMethod]
    [DataRow(3, 4)]
    [DataRow(3, -1)]
    [DataRow(10, 11)]
    public void MoreDroppedThanASideHoldsIsRefusedAtGo(int trialsPerSide, int dropped)
    {
        var task = Fixture.Task("task-discrimination-left-right.yml", 4);
        task.Spouts.BiasCorrection.TrialsPerSide = trialsPerSide;
        task.Spouts.BiasCorrection.TrialsDroppedAfterMove = dropped;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())),
            "spouts.biasCorrection.trialsDroppedAfterMove (" + dropped + ") must be 0 to spouts.biasCorrection.trialsPerSide (" + trialsPerSide + ")");
        foreach (var fine in new[] { 0, 1, trialsPerSide })
        {
            task = Fixture.Task("task-discrimination-left-right.yml", 4);
            task.Spouts.BiasCorrection.TrialsPerSide = trialsPerSide;
            task.Spouts.BiasCorrection.TrialsDroppedAfterMove = fine;
            Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "trialsDroppedAfterMove " + fine);
        }
    }

    [TestMethod]
    public void NoneDroppedMovesOnEachCountedTrialWhileTheGapLastsUpToMaxOffset()
    {
        // trialsDroppedAfterMove 0: the buffers slide on, so once both are full each counted response past threshold moves.
        var bias = Rules.Make(t => On(t, 3, 170, 0));
        for (int i = 0; i < 3; i++) Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        Assert.AreEqual(50, Respond(bias, TargetWords.Right, Choice.Left).Steps);
        Assert.AreEqual(50, Respond(bias, TargetWords.Right, Choice.Left).Steps, "the next counted trial, nothing dropped");
        Assert.AreEqual(50, Respond(bias, TargetWords.Left, Choice.Left).Steps);
        Assert.IsNull(Respond(bias, TargetWords.NoReward, Choice.Left), "an uncounted trial moves nothing");
        Assert.AreEqual(20, Respond(bias, TargetWords.Left, Choice.Left).Steps, "held to maxOffsetSteps 170");
        Assert.AreEqual(170, Steps(bias));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left), "at the cap");
        Assert.AreEqual(170, Steps(bias));
    }

    [TestMethod]
    public void OneDroppedOfThreeNeedsOneNewResultASideForTheNextMove()
    {
        var bias = Rules.Make(t => On(t, 3, 500, 1));
        for (int i = 0; i < 3; i++) Respond(bias, TargetWords.Left, Choice.Left);
        for (int i = 0; i < 2; i++) Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        Assert.AreEqual(50, Respond(bias, TargetWords.Right, Choice.Left).Steps);
        // Each side now holds 2: a new left result fills the left, the right still short.
        Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left));
        Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left), "the left slides on, the right still holds 2");
        Assert.AreEqual(50, Respond(bias, TargetWords.Right, Choice.Left).Steps, "one new result a side");
        Assert.AreEqual(100, Steps(bias));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(3)]
    public void AtTheCapNothingIsDropped(int dropped)
    {
        var bias = Rules.Make(t => On(t, 3, 170, dropped));
        for (int i = 0; i < 40 && Steps(bias) < 170; i++)
        {
            Respond(bias, TargetWords.Left, Choice.Left);
            Respond(bias, TargetWords.Right, Choice.Left);
        }
        Assert.AreEqual(170, Steps(bias));
        // Both sides full again (left all correct, right all wrong), every response held at the cap.
        for (int i = 0; i < 3; i++)
        {
            Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left));
            Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        }
        // The left turns all wrong (still held, then no gap): no move, so nothing dropped, and a single right-correct
        // response then finds both sides full: left 0/3, right 1/3, back toward the mouse's right.
        for (int i = 0; i < 3; i++) Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Right));
        Assert.AreEqual(-50, Respond(bias, TargetWords.Right, Choice.Right).Steps);
        Assert.AreEqual(120, Steps(bias));
    }

    [TestMethod]
    public void GoNoGoRefusesItOn()
    {
        // One spout: there is no other side to bring nearer. Off, go/no-go runs as ever.
        var task = Fixture.Task("task-discrimination-go-no-go.yml", 4);
        Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())));
        task.Spouts.BiasCorrection.Enabled = true;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "spouts.biasCorrection.enabled is for two spouts: discriminationGoNoGo uses the left spout alone");
        foreach (var file in new[] { "task-localization.yml", "task-discrimination-left-right.yml" })
        {
            task = Fixture.Task(file, 4);
            Assert.IsTrue(task.Spouts.BiasCorrection.Enabled, file + ": on as written");
            Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), file);
        }
    }

    [TestMethod]
    public void TheRuleMovesOnceBothSidesAreFullThenStartsAgain()
    {
        var bias = Rules.Make(t => On(t, 3, 500));
        for (int i = 0; i < 3; i++) Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left), "the right side is empty");
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        var move = Respond(bias, TargetWords.Right, Choice.Left);
        Assert.IsTrue(move.Axis == SpoutAxis.BaseTransverse && move.Steps == 50, "1 - 0 above 0.3: toward the mouse's left");
        Assert.AreEqual(50, Steps(bias));
        // Both buffers emptied: the next response alone moves nothing.
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Left));
        Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Left));
        // Refilled right-handed: back the other way.
        Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Right));
        Assert.IsNull(Respond(bias, TargetWords.Left, Choice.Right));
        Assert.IsNull(Respond(bias, TargetWords.Right, Choice.Right));
        Assert.AreEqual(-50, Respond(bias, TargetWords.Right, Choice.Right).Steps, "left 1/3 correct, right 3/3");
        Assert.AreEqual(0, Steps(bias));
        // A difference of exactly threshold or less moves nothing: 2/3 against 1/3 is not above 0.34.
        var even = Rules.Make(t => { On(t, 3, 500); t.Spouts.BiasCorrection.Threshold = 0.34; });
        foreach (var choice in new[] { Choice.Left, Choice.Left, Choice.Right }) Respond(even, TargetWords.Left, choice);
        foreach (var choice in new[] { Choice.Right, Choice.Left, Choice.Left }) Assert.IsNull(Respond(even, TargetWords.Right, choice));
    }

    [DataTestMethod]
    [DataRow(4, 1)]
    [DataRow(8, 5)]
    [DataRow(7, 4)]
    [DataRow(3, 0)]
    public void AGapOfExactlyTheThresholdNeverMoves(int leftCorrect, int rightCorrect)
    {
        // At the defaults (10 a side, 0.3) a 3-in-10 gap is not above 0.3, whatever the doubles round to (0.8 - 0.5 > 0.3, 0.7 - 0.4 < 0.3).
        foreach (var mirrored in new[] { false, true })
        {
            var bias = Rules.Make(t => On(t, 10, 500));
            for (int i = 0; i < 10; i++) Respond(bias, mirrored ? TargetWords.Right : TargetWords.Left, i < leftCorrect ? (mirrored ? Choice.Right : Choice.Left) : (mirrored ? Choice.Left : Choice.Right));
            for (int i = 0; i < 10; i++) Assert.IsNull(Respond(bias, mirrored ? TargetWords.Left : TargetWords.Right, i < rightCorrect ? (mirrored ? Choice.Left : Choice.Right) : (mirrored ? Choice.Right : Choice.Left)));
        }
    }

    [TestMethod]
    public void TheRuleCountsOnlySideTrialsAnsweredWithBothSpoutsAndLaserOffRepeatsIncluded()
    {
        Assert.IsTrue(TrialRules.CountsForBias(Row(TargetWords.Left, Choice.Right)));
        Assert.IsFalse(TrialRules.CountsForBias(Row(TargetWords.NoReward, Choice.Right)), "a probe");
        Assert.IsFalse(TrialRules.CountsForBias(Row(TargetWords.Left, Choice.NoResponse)), "a miss");
        Assert.IsFalse(TrialRules.CountsForBias(new TrialRow { target = TargetWords.Left, choice = Choice.Left, singleSpoutOffered = true }), "one spout");
        Assert.IsTrue(TrialRules.CountsForBias(new TrialRow { target = TargetWords.Left, choice = Choice.Left, repeatCount = 1 }), "a repeat has a right answer");
        Assert.IsFalse(TrialRules.CountsForBias(new TrialRow { target = TargetWords.Random, choice = Choice.Left }), "a random probe");
        Assert.IsFalse(TrialRules.CountsForBias(new TrialRow { target = TargetWords.NoReward, choice = Choice.Left, repeatCount = 1 }), "a repeated probe");
        Assert.IsFalse(TrialRules.CountsForBias(new TrialRow { target = TargetWords.Left, choice = Choice.Left, laserPowerMw = 3 }), "the laser on");
    }

    [DataTestMethod]
    [DataRow(true, 501, 500, "spouts.biasCorrection.startOffsetSteps (501) must be within spouts.biasCorrection.maxOffsetSteps (500) either way")]
    [DataRow(true, -501, 500, "spouts.biasCorrection.startOffsetSteps (-501) must be within spouts.biasCorrection.maxOffsetSteps (500) either way")]
    [DataRow(false, 300, 500, "spouts.biasCorrection.startOffsetSteps (300) must be 0 with spouts.biasCorrection.enabled off")]
    public void ACarriedOffsetPastMaxOffsetOrWithTheCorrectionOffIsRefusedAtGo(bool enabled, int startOffsetSteps, int maxOffsetSteps, string refusal)
    {
        // task.py's same rules; at the cap either way it passes.
        var task = Fixture.Task("task-discrimination-left-right.yml", 4);
        var bias = task.Spouts.BiasCorrection;
        bias.Enabled = enabled;
        bias.StartOffsetSteps = startOffsetSteps;
        bias.MaxOffsetSteps = maxOffsetSteps;
        StringAssert.Contains(Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), refusal);
        foreach (var fine in new[] { -maxOffsetSteps, 0, maxOffsetSteps })
        {
            task = Fixture.Task("task-discrimination-left-right.yml", 4);
            task.Spouts.BiasCorrection.StartOffsetSteps = fine;
            task.Spouts.BiasCorrection.MaxOffsetSteps = maxOffsetSteps;
            Assert.AreEqual("accepted", Fixture.Refusal(() => Fixture.Check(task, Fixture.Speakers())), "startOffsetSteps " + fine);
        }
    }

    [TestMethod]
    public void TheCarriedOffsetIsMovedOnceAtTheStartAndStartsTheSum()
    {
        // No start move with the correction off or nothing carried; the sum starts at 0.
        Assert.IsNull(Rules.Make(t => t.Spouts.BiasCorrection.Enabled = false).StartMove, "off");
        Assert.IsNull(Rules.Make(t => On(t, 3, 170)).StartMove, "nothing carried");
        // Carried 150 toward the mouse's left: one 150-step move of the base, and every row counts from 150.
        var rules = Rules.Make(t => { On(t, 3, 170); t.Spouts.BiasCorrection.StartOffsetSteps = 150; });
        var start = rules.StartMove;
        Assert.IsTrue(start.Axis == SpoutAxis.BaseTransverse && start.Steps == 150);
        Assert.AreEqual(150, Steps(rules));
        // The cap counts the carry: a left licker's first move is held to 170, then nothing more moves.
        var run = LeftLicker(rules, 1500);
        CollectionAssert.AreEqual(new[] { 20 }, run.Outcomes.Where(o => o.BiasMove != null).Select(o => o.BiasMove.Steps).ToArray());
        Assert.AreEqual(150, run.Outcomes.First().Row.Value.biasCorrectionSteps);
        Assert.AreEqual(170, run.Outcomes.Last().Row.Value.biasCorrectionSteps);
        // Carried the other way, the same mouse is stepped back from -170 toward its left; the buffers start empty.
        var back = LeftLicker(Rules.Make(t => { On(t, 3, 170); t.Spouts.BiasCorrection.StartOffsetSteps = -170; }), 1500);
        var made = back.Outcomes.Where(o => o.BiasMove != null).ToList();
        Assert.IsTrue(made.Count > 1 && made.Take(2).All(o => o.BiasMove.Steps == 50), "50-step moves toward the left");
        CollectionAssert.AreEqual(new[] { -170, -120 }, made.Take(2).Select(o => o.Row.Value.biasCorrectionSteps).ToArray());
        var counted = back.Outcomes.TakeWhile(o => o != made[0]).Select(o => o.Row.Value).Concat(new[] { made[0].Row.Value }).Where(TrialRules.CountsForBias).ToList();
        Assert.IsTrue(counted.Count(r => r.target == TargetWords.Left) >= 3 && counted.Count(r => r.target == TargetWords.Right) >= 3, "the first move waits for full buffers");
        // Carried to the cap on the mouse's side: it pushes further into it, so nothing moves and every row stays at 170.
        var capped = LeftLicker(Rules.Make(t => { On(t, 3, 170); t.Spouts.BiasCorrection.StartOffsetSteps = 170; }), 1500);
        Assert.IsFalse(capped.Outcomes.Any(o => o.BiasMove != null), "no move past the cap");
        Assert.IsTrue(capped.Outcomes.All(o => o.Row.Value.biasCorrectionSteps == 170));
    }

    [TestMethod]
    public void OffItSendsNothing()
    {
        // Off (go/no-go's and the model's default): no move, every row 0, however biased the mouse.
        var run = LeftLicker(Rules.Make(t => t.Spouts.BiasCorrection.Enabled = false), 400);
        Assert.IsTrue(run.Outcomes.Count > 20 && run.Outcomes.Any(o => o.Row.Value.choice == Choice.Left && o.Row.Value.target == TargetWords.Right), "a biased run");
        Assert.IsTrue(run.Outcomes.All(o => o.BiasMove == null && o.Row.Value.biasCorrectionSteps == 0));
        Assert.AreEqual(0, Sent(run).Count);
    }

    [TestMethod]
    public void WithTheSpoutsAlwaysInTheMovesStillGoAtTheIti()
    {
        var run = LeftLicker(Rules.Make(t => { On(t, 3, 170); t.Spouts.AlwaysIn = new List<bool> { true }; }), 1500);
        var made = run.Outcomes.Where(o => o.BiasMove != null).Select(o => o.BiasMove).ToList();
        Assert.IsTrue(made.Count > 0);
        CollectionAssert.AreEqual(made, Sent(run).Select(e => e.Trial.BiasMove).ToList());
    }

    [TestMethod]
    public void OnALeftLickingMouseStepsTheSpoutsToItsLeftUpToMaxOffset()
    {
        // 3 counted trials a side, 50 steps a move, 170 at most: 50, 100, 150, then the last move held to 170.
        var run = LeftLicker(Rules.Make(t => On(t, 3, 170)), 1500);
        var outcomes = run.Outcomes;
        var made = outcomes.Where(o => o.BiasMove != null).ToList();
        CollectionAssert.AreEqual(new[] { 50, 50, 50, 20 }, made.Select(o => o.BiasMove.Steps).ToArray());
        Assert.IsTrue(made.All(o => o.BiasMove.Axis == SpoutAxis.BaseTransverse));
        CollectionAssert.AreEqual(new[] { 0, 50, 100, 150 }, made.Select(o => o.Row.Value.biasCorrectionSteps).ToArray(), "each row the sum before its own move");
        Assert.AreEqual(170, outcomes.Last().Row.Value.biasCorrectionSteps);

        // The same moves replayed through a fresh rule from the rows; between moves each side fills again from empty.
        var replay = Rules.Make(t => On(t, 3, 170));
        var since = new List<TrialRow>();
        foreach (var outcome in outcomes)
        {
            var row = outcome.Row.Value;
            var steps = row.biasCorrectionSteps;
            var move = replay.CorrectBias(row);
            Assert.AreEqual(steps, row.biasCorrectionSteps, "trial " + row.trialNumber);
            Assert.AreEqual(outcome.BiasMove == null ? (int?)null : outcome.BiasMove.Steps, move == null ? (int?)null : move.Steps, "trial " + row.trialNumber);
            since.Add(row);
            if (move == null) continue;
            var counted = since.Where(TrialRules.CountsForBias).ToList();
            Assert.IsTrue(counted.Count(r => r.target == TargetWords.Left) >= 3 && counted.Count(r => r.target == TargetWords.Right) >= 3, "trial " + row.trialNumber);
            since.Clear();
        }

        // Each sent at the next Iti event after its outcome, as the next interval begins, rewarded or not.
        var sent = Sent(run);
        Assert.AreEqual(made.Count, sent.Count);
        foreach (var outcome in made)
        {
            var at = run.Events.IndexOf(run.Events.First(e => e.Kind == TrialEventKind.Outcome && e.Outcome == outcome));
            var iti = run.Events.Skip(at).First(e => e.Kind == TrialEventKind.Iti);
            Assert.AreSame(outcome.BiasMove, iti.Trial.BiasMove, "trial " + outcome.Row.Value.trialNumber + (outcome.Rewarded ? ", rewarded" : ", unrewarded"));
        }
        Assert.IsTrue(made.Any(o => o.Rewarded) && made.Any(o => !o.Rewarded), "rewarded and unrewarded moves seen");
    }
}
