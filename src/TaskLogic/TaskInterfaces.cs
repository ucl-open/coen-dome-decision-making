using CoenRigs.Core;
using CoenRigs.Opto;
using CoenRigs.Trials;
using LaserEndMode = UclOpenCoenDomeDecisionMakingTask.LaserEndMode;
using OptoDevice = UclOpenCoenDomeDecisionMakingTask.OptoDevice;
using System.Collections.Generic;
using System.Linq;

// The generated task types (UclOpenCoenDomeDecisionMakingTask.Generated.cs) as lib-coen-rigs' trial-condition and opto code reads them.
namespace UclOpenCoenDomeDecisionMakingTask
{
    /// <summary>The task file's curriculum block, checked by CoenRigs.Core CurriculumCheck.</summary>
    partial class Curriculum : ICurriculum
    {
    }

    /// <summary>One of the task's trialConditions, built by CoenRigs.Trials TrialConditions.</summary>
    partial class TrialCondition : ITrialCondition
    {
    }

    /// <summary>The task's parameters, whose trials are drawn from its trialConditions and whose optogenetics CoenRigs.Opto checks.</summary>
    partial class UclOpenCoenDomeDecisionMakingTaskParameters : IConditionedTask, IOptoTask
    {
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions == null ? null : TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return Curriculum; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return Optogenetics != null && Optogenetics.On; } }
        IOptogenetics IOptoTask.Optogenetics { get { return Optogenetics; } }
        // A combination's values: each list field holds its one entry (CoenRigs.Opto reads IOptoTask on combinations only).
        double IOptoTask.ItiMinSeconds { get { return TrialStructure.ItiMinSeconds[0]; } }
        double IOptoTask.StimulusToResponseWindowSeconds { get { return TrialStructure.StimulusToResponseWindowSeconds[0]; } }
        double? IOptoTask.ResponseWindowSeconds { get { return TrialStructure.ResponseWindowSeconds[0]; } }
        double? IOptoTask.StimulusDurationSeconds { get { return Stimulus.DurationSeconds[0]; } }
        double? IOptoTask.ResponseToStimulusOffSeconds { get { return Stimulus.ResponseToStimulusOffSeconds[0]; } }
    }

    /// <summary>The optogenetics block as CoenRigs.Opto reads it; the bools are what ConnectOptoForTask and ConditionedTaskLogsOpto
    /// select on TaskConfig. Not task fields, so never written to Settings_Task.</summary>
    partial class Optogenetics : IOptogenetics
    {
        [Newtonsoft.Json.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
        public bool On { get { return Device != OptoDevice.None; } }

        [Newtonsoft.Json.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
        public bool ZapitBonsai { get { return Device == OptoDevice.ZapitBonsai; } }

        CoenRigs.Trials.OptoDevice IOptogenetics.Device { get { return OptoChoices.Parse<CoenRigs.Trials.OptoDevice>(Device); } }
        CoenRigs.Trials.LaserEndMode IOptogenetics.LaserEnd { get { return OptoChoices.Parse<CoenRigs.Trials.LaserEndMode>(LaserEnd); } }

        // A combination's laser values: each list field holds its one entry (CoenRigs.Opto reads them per combination and per
        // trial; the task's own block only for the experiment fields above).
        double? IOptogenetics.LaserPowerMw { get { return LaserPowerMw[0]; } }
        double IOptogenetics.LaserOnProbability { get { return LaserOnProbability[0]; } }
        double IOptogenetics.LaserToStimulusSeconds { get { return LaserToStimulusSeconds[0]; } }
        int IOptogenetics.TrialsBeforeLaser { get { return TrialsBeforeLaser[0]; } }
        double? IOptogenetics.LaserDurationSeconds { get { return LaserDurationSeconds[0]; } }
    }
}
