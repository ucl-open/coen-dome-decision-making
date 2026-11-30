using OpenRigs.Core;
using OpenRigs.Opto;
using OpenRigs.Trials;
using System.Collections.Generic;
using System.Linq;

// The generated task types (UclOpenCoenDomeDecisionMakingTask.Generated.cs) as lib-open-rigs' trial-condition and opto code reads them.
namespace UclOpenCoenDomeDecisionMakingTask
{
    /// <summary>The task file's curriculum block, checked by OpenRigs.Core CurriculumCheck.</summary>
    partial class Curriculum : ICurriculum
    {
    }

    /// <summary>One of the task's trialConditions, built by OpenRigs.Trials TrialConditions.</summary>
    partial class TrialCondition : ITrialCondition
    {
    }

    /// <summary>The task's parameters, whose trials are drawn from its trialConditions and whose optogenetics OpenRigs.Opto checks.</summary>
    partial class UclOpenCoenDomeDecisionMakingTaskParameters : IConditionedTask, IOptoTask
    {
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions == null ? null : TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return Curriculum; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return Optogenetics != null && Optogenetics.On; } }
        IOptogenetics IOptoTask.Optogenetics { get { return Optogenetics; } }
        double IOptoTask.ItiMinSeconds { get { return TrialStructure.ItiMinSeconds; } }
        double IOptoTask.StimulusToResponseWindowSeconds { get { return TrialStructure.StimulusToResponseWindowSeconds; } }
        double? IOptoTask.ResponseWindowSeconds { get { return TrialStructure.ResponseWindowSeconds; } }
        double? IOptoTask.StimulusDurationSeconds { get { return Stimulus.DurationSeconds; } }
        double? IOptoTask.ResponseToStimulusOffSeconds { get { return Stimulus.ResponseToStimulusOffSeconds; } }
    }

    /// <summary>The optogenetics block as OpenRigs.Opto reads it; the bools are what ConnectOptoForTask and ConditionedTaskLogsOpto
    /// select on TaskConfig. Not task fields, so never written to Settings_Task.</summary>
    partial class Optogenetics : IOptogenetics
    {
        [Newtonsoft.Json.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
        public bool On { get { return Device != OptoDevice.None; } }

        [Newtonsoft.Json.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
        public bool ZapitBonsai { get { return Device == OptoDevice.ZapitBonsai; } }

        [Newtonsoft.Json.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
        public bool ZapitMatlab { get { return Device == OptoDevice.ZapitMatlab; } }

        OpenRigs.Opto.OptoDevice IOptogenetics.Device { get { return OptoChoices.Parse<OpenRigs.Opto.OptoDevice>(Device); } }
        OpenRigs.Opto.LaserEndMode IOptogenetics.LaserEnd { get { return OptoChoices.Parse<OpenRigs.Opto.LaserEndMode>(LaserEnd); } }
    }
}
