using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OpenRigs.Opto.ZapitBonsai;
using UclOpenCoenDomeDecisionMakingTask;

/// <summary>
/// Zapit-Bonsai's laser-duration limit, held where its authority lives (app-rig-control re-audit, 28 Nov 2026, M-C: lib-open-rigs'
/// vector test restated the formula, and nothing ran the shared vectors through this repo's TrialDraw). tests\fixtures\
/// zapit-laser-limit-vectors.json is a copy of app-rig-control's tests\fixtures\zapit-laser-limit-vectors.json, the same
/// bytes (app-rig-control's test_zapit_laser_vectors checks the copies when this clone is beside it; copy that file here
/// whenever it changes, never edit this one): each vector a task's laser timing and a Zapit bank's shape, with C#'s verdict
/// and limit, which app-rig-control's Python (zapit.laser_verdict) must give too. Here each vector's task (the shipped
/// discrimination task with the vector's timing, laser fields and conditions) is drawn by the real TrialDraw on a bank of
/// the vector's shape read by the real ZapitBank.Load: the verdict and the across-combinations limit must be the vector's,
/// and, for a vector with one laser, a laser at the limit must pass and one a millisecond over it be refused.
/// </summary>
[TestClass]
public class ZapitLaserLimitVectorTests
{
    static readonly string Vectors = Path.Combine(Fixture.Repo(), "tests", "fixtures", "zapit-laser-limit-vectors.json");

    // The problems a laser vector may raise (TrialDraw.LaserProblems' two sentences); any other means the task built here
    // is not the vector's, and the test says so rather than judging the laser on it.
    static bool IsLaser(string problem)
    {
        return problem.Contains("so Zapit can be armed for the next trial in time") || problem.Contains("across the combinations");
    }

    static List<string> Problems(string refusal)
    {
        if (refusal == "accepted") return new List<string>();
        var body = refusal.StartsWith("The task cannot be run: ") ? refusal.Substring("The task cannot be run: ".Length) : refusal;
        body = body.TrimEnd('.');
        return Regex.Split(body, "; (?=trialConditions|optogenetics|spouts|trialStructure|stimulus|reward|penalty|repeats|response|visualStimulus|auditoryStimulus)").ToList();
    }

    // A bank of the vector's shape (index version 2, read by OpenRigs.Zapit ZapitBank.Load): each condition's scan cycle of
    // cycleSamples rows and its laser-on variant at 3 mW with a ramp tail of tailCycles cycles, every sample 0 V.
    static OpenRigs.Zapit.ZapitBank Bank(JObject shape, string dir)
    {
        Directory.CreateDirectory(dir);
        var rate = (double)shape["sampleRate"];
        var lengths = shape["cycleSamples"].Select(v => (int)v).ToList();
        var tails = shape["tailCycles"].Select(v => (int)v).ToList();
        var conditions = new List<string>();
        var scanRows = 0;
        for (int c = 0; c < lengths.Count; c++)
        {
            int n = lengths[c], t = tails[c];
            var variant = "{{\"laser_on\": {0}, \"power_mw\": {1}, \"capped_power_mw\": {1}, \"power_capped\": false, \"laser_cycle\": null, \"laser_tail\": null, \"tail_cycles\": {2}, \"tail_replaces\": {3}}}";
            var off = string.Format(variant, "false", "0.0", t, t == 0 ? 1 : 0);
            var on = string.Format(variant, "true", "3.0", t, t == 0 ? 1 : 0);
            conditions.Add(string.Format("{{\"condition\": {0}, \"points_mm\": [[1.5, -0.7]], \"stereotaxic_mm\": [[1.5, -0.7]], \"n_points\": 1, \"scan_cycle\": {{\"offset\": {1}, \"length\": {2}}}, \"scan_end\": {{\"offset\": {3}, \"length\": 1}}, \"variants\": [{4}, {5}]}}",
                c + 1, scanRows, n, scanRows + n, off, on));
            scanRows += n + 1;
        }
        var bin = new byte[scanRows * 3 * sizeof(float)];
        File.WriteAllBytes(Path.Combine(dir, "Settings_ZapitBank_T.bin"), bin);
        string hash;
        using (var sha = System.Security.Cryptography.SHA256.Create()) hash = string.Concat(sha.ComputeHash(bin).Select(b => b.ToString("x2")));
        var json = Path.Combine(dir, "Settings_ZapitBank_T.json");
        File.WriteAllText(json, string.Format(CultureInfo.InvariantCulture, "{{\"version\": 2, \"bin\": \"Settings_ZapitBank_T.bin\", \"sample_rate\": {0:R}, \"ceiling_mw\": 1e9, \"scan_channels\": [\"galvo_x\", \"galvo_y\", \"led\"], \"scan_rows\": {1}, \"laser_rows\": 0, " +
            "\"hashes\": {{\"bin\": \"{2}\", \"scanner_fit\": \"\", \"laser_curve\": \"\", \"sample\": \"\"}}, \"conditions_name\": \"vector.yml\", \"conditions_sha256\": \"\", \"conditions\": [{3}]}}",
            rate, scanRows, hash, string.Join(", ", conditions)));
        return OpenRigs.Zapit.ZapitBank.Load(json);
    }

    static object Value(JToken token)
    {
        if (token.Type == JTokenType.Array) return token.Select(Value).ToList();
        if (token.Type == JTokenType.Integer) return (double)(long)token;
        if (token.Type == JTokenType.Float) return (double)token;
        return token.ToObject<object>();
    }

    // The shipped discrimination task (a stage that sets no timing) with the vector's timing, laser end and laser, and its
    // trial conditions (their weights and laser fields, each a left target); everything else permissive, so only the laser
    // can be refused: no stimulus cap (its stimulusOff rules; the stimulus off at the response), spouts always in with a short drink, a wide interval range.
    static UclOpenCoenDomeDecisionMakingTaskParameters Task(JObject vector, double? weightedLaser = null)
    {
        var parameters = (JObject)vector["taskParameters"];
        var structure = (JObject)parameters["trialStructure"];
        var opto = (JObject)parameters["optogenetics"];
        var task = Fixture.Task("task-discrimination-left-right.yml", 1);
        task.TrialStructure.ItiMinSeconds = (double)structure["itiMinSeconds"];
        task.TrialStructure.StimulusToResponseWindowSeconds = (double)structure["stimulusToResponseWindowSeconds"];
        task.TrialStructure.ResponseWindowSeconds = (double)structure["responseWindowSeconds"];
        task.Optogenetics.ZapitBonsai = true;
        task.Optogenetics.LaserPowerMw = 3;
        task.Optogenetics.LaserOnProbability = 0.5;
        task.Optogenetics.LaserEnd = (string)opto["laserEnd"] == "stimulusOff" ? LaserEndMode.StimulusOff : LaserEndMode.Duration;
        task.Optogenetics.LaserToStimulusSeconds = (double)opto["laserToStimulusSeconds"];
        task.Optogenetics.LaserDurationSeconds = weightedLaser ?? (double)opto["laserDurationSeconds"];
        task.Stimulus.DurationSeconds = null;
        task.Stimulus.ResponseToStimulusOffSeconds = 0;
        task.Spouts.AlwaysIn = true;
        task.Spouts.StimulusToSpoutsInSeconds = 0;
        task.Spouts.RewardConsumptionSeconds = 0;
        task.TrialConditions = parameters["trialConditions"].Select(c =>
        {
            var pairs = new List<object> { "target", "left" };
            foreach (var p in ((JObject)c["set"]).Properties())
            {
                pairs.Add(p.Name);
                // weightedLaser: every weighted condition's own laser at this duration (a zero-weight one keeps its own)
                pairs.Add(weightedLaser != null && p.Name == "optogenetics.laserDurationSeconds" && (double)c["weight"] > 0 ? weightedLaser.Value : Value(p.Value));
            }
            return Fixture.Condition((int)c["weight"], pairs.ToArray());
        }).ToList();
        task.TrialStructure.ItiMaxSeconds = Math.Max(task.TrialStructure.ItiMaxSeconds, 100);
        return task;
    }

    static string Draw(UclOpenCoenDomeDecisionMakingTaskParameters task, OpenRigs.Zapit.ZapitBank bank)
    {
        return Fixture.Refusal(() => new TrialDraw(Fixture.Text(task), Fixture.Speakers(), bank));
    }

    // This run's folder of the vectors' banks (one per vector), deleted however the test ends: they were left in %TEMP%.
    string banks;

    [TestCleanup]
    public void DeleteBanks()
    {
        if (banks != null && Directory.Exists(banks)) Directory.Delete(banks, true);
    }

    [TestMethod]
    public void EveryVectorsVerdictAndLimitAreTrialDrawsOwn()
    {
        var vectors = JObject.Parse(File.ReadAllText(Vectors))["vectors"].Cast<JObject>().ToList();
        Assert.IsTrue(vectors.Count >= 200, "the vectors are there");
        var failures = new List<string>();
        var checkedLimits = 0;
        banks = Path.Combine(Path.GetTempPath(), "dm-zapit-vectors-" + Guid.NewGuid().ToString("N"));
        for (int i = 0; i < vectors.Count; i++)
        {
            var vector = vectors[i];
            var name = (string)vector["name"];
            var cs = (JObject)vector["csharp"];
            var bank = Bank((JObject)vector["bank"], Path.Combine(banks, i.ToString(CultureInfo.InvariantCulture)));
            // What a Zapit trial outlasts its laser, as the vector's verdict counted it
            if (Math.Abs(ZapitDaqTrial.FreeAfterLaserSeconds(bank) - (double)cs["freeAfterLaserSeconds"]) > 1e-9)
            {
                failures.Add(string.Format("{0}: FreeAfterLaserSeconds {1}, the vector {2}", name, ZapitDaqTrial.FreeAfterLaserSeconds(bank), cs["freeAfterLaserSeconds"]));
                continue;
            }
            var task = Task(vector);
            var said = Draw(task, bank);
            var problems = Problems(said);
            var other = problems.Where(p => !IsLaser(p)).ToList();
            if (other.Count > 0)
            {
                failures.Add(string.Format("{0}: the task built is not the vector's alone: {1}", name, string.Join("; ", other)));
                continue;
            }
            var accepted = (bool)cs["accepted"];
            if ((problems.Count == 0) != accepted)
            {
                failures.Add(string.Format("{0}: TrialDraw says {1}, the vector {2}", name, said, accepted ? "accepted" : "refused"));
                continue;
            }
            var limit = (double)cs["limitSeconds"];
            var weighted = vector["combinations"].Where(c => (double)c["weight"] > 0).Max(c => (double)c["laserDurationSeconds"]);
            if (!accepted && weighted > limit + 1e-9)
            {
                // The across-combinations limit TrialDraw names, the vector's
                var across = Regex.Match(said, @"must be at most ([-0-9.eE+]+) s across the combinations");
                if (!across.Success || Math.Abs(double.Parse(across.Groups[1].Value, CultureInfo.InvariantCulture) - limit) > 1e-6 * Math.Max(1, Math.Abs(limit)))
                {
                    failures.Add(string.Format("{0}: the vector's limit {1} s, TrialDraw says {2}", name, limit, said));
                    continue;
                }
            }
            // The limit's value, on every vector (limitSeconds is the across-combinations limit: the longest weighted laser within it).
            // Every weighted laser (the task's one, or each condition's own) is set to the limit, then a millisecond over it. A
            // zero-weight condition keeps its own laser, and a combination's own limit (trial end + itiMinSeconds less the overhead)
            // can be below the across one (lead and interval taken from different combinations), so a per-combination refusal may
            // stand; the across rule must not fire at the limit, must fire a millisecond over it, and say the vector's limit there.
            checkedLimits++;
            if (limit > 0)
            {
                var at = Draw(Task(vector, limit), bank);
                if (at.Contains("across the combinations") || !Problems(at).All(IsLaser) || (accepted && at != "accepted"))
                    failures.Add(string.Format("{0}: every weighted laser at its {1} s limit gives {2}", name, limit, at));
            }
            var over = Draw(Task(vector, Math.Max(limit, 0) + 0.001), bank);
            var overAcross = Regex.Match(over, @"must be at most ([-0-9.eE+]+) s across the combinations");
            if (!overAcross.Success || !Problems(over).All(IsLaser)
                || Math.Abs(double.Parse(overAcross.Groups[1].Value, CultureInfo.InvariantCulture) - limit) > 1e-6 * Math.Max(1, Math.Abs(limit)))
                failures.Add(string.Format("{0}: every weighted laser a millisecond over its {1} s limit gives {2}", name, limit, over));
        }
        Assert.AreEqual(0, failures.Count, failures.Count + " of " + vectors.Count + " vectors:\n" + string.Join("\n", failures.Take(20)) + (failures.Count > 20 ? "\n..." : ""));
        Assert.IsTrue(checkedLimits >= 10, "the limit itself is checked on many vectors");
    }
}
