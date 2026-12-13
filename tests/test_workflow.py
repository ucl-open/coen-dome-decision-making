"""What src\\main.bonsai must keep: Harp-timed task logic, the shared blocks, and the bugs found fixed."""

import re
import xml.etree.ElementTree as ET
from pathlib import Path

import yaml
from coen_rigs.rigs import workflow_checks
from coen_rigs.rigs import workflow_lint as lint


ROOT = Path(__file__).parents[1]
W = "{https://bonsai-rx.org/2018/workflow}"
XSI = "{http://www.w3.org/2001/XMLSchema-instance}type"
TEXT = (ROOT / "src" / "main.bonsai").read_text(encoding="utf-8-sig")
MAIN = ET.fromstring(TEXT.encode("utf-8"))


def _kind(node):
    combinator = node.find(W + "Combinator")
    return combinator.get(XSI) if combinator is not None else node.get(XSI)


def _named(name, root=MAIN):
    return next(e for e in root.iter(W + "Expression") if e.findtext(W + "Name") == name)


def _scope(node):
    workflow = node.find(W + "Workflow")
    nodes = list(workflow.find(W + "Nodes"))
    edges = [(int(e.get("From")), int(e.get("To")), e.get("Label")) for e in workflow.find(W + "Edges")]
    return nodes, edges


def _upstream(edges, start):
    seen, frontier = set(), [start]
    while frontier:
        to = frontier.pop()
        for a, b, _ in edges:
            if b == to and a not in seen:
                seen.add(a)
                frontier.append(a)
    return seen


def test_rewarded_follows_the_boards_answer():
    # F12: rewarded is the board's answer to the valve's write, through lib's TrialOutcomeEffects (the reward requested first, then the row by
    # RewardedAsDelivered over RewardDelivered, which Rewards declares before it), so a reward the board never answered (a stop cut it off) logs
    # it unrewarded or not at all. Included once, and no row of main.bonsai's own goes into TrialRow around it.
    effects = 'Path="CoenRigs.Blocks:TrialOutcomeEffects.bonsai"'
    assert TEXT.count(effects) == 1
    assert not [e for e in MAIN.iter(W + "Expression") if e.get(XSI) == "MulticastSubject" and e.findtext(W + "Name") == "TrialRow"]
    assert TEXT.index('Path="CoenRigs.Devices:Rewards.bonsai"') < TEXT.index(effects)
    rewarded = yaml.safe_load((ROOT / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))["rewarded"]["description"]
    assert rewarded.startswith("True when the board answered the write that opened the valve") and "had not answered by the next outcome" in rewarded


PICK = "trl:PickTrialEvents"
TRL = "{clr-namespace:CoenRigs.Trials;assembly=CoenRigs.Trials}"


def _downstream(edges, start):
    seen, frontier = set(), [start]
    while frontier:
        at = frontier.pop()
        for a, b, _ in edges:
            if a == at and b not in seen:
                seen.add(b)
                frontier.append(b)
    return seen


def _reached(kind, cue=None, group="TaskLogic"):
    """What each PickTrialEvents of `kind` (and `cue`) in `group` sends to: multicast subjects and includes, by name."""
    nodes, edges = _scope(_named(group))
    picks = [i for i, n in enumerate(nodes) if _kind(n) == PICK and n.find(W + "Combinator").findtext(TRL + "Kind") == kind
             and n.find(W + "Combinator").findtext(TRL + "Cue") == cue]
    assert picks, (kind, cue)
    reached = set()
    for p in picks:
        for i in _downstream(edges, p):
            if nodes[i].get(XSI) == "MulticastSubject":
                reached.add(nodes[i].findtext(W + "Name"))
            elif nodes[i].get("Path"):
                reached.add(nodes[i].get("Path").split(":")[1] + (f" Set={nodes[i].findtext(W + 'Set')}" if nodes[i].findtext(W + "Set") else ""))
            elif _kind(nodes[i]) == "trl:ZapitDaqTrialCommand":
                reached.add(nodes[i].findtext(W + "Name"))
    return reached


def test_task_logic_runs_the_trial_loop():
    # One state machine for both dome tasks (lib-coen-rigs TrialLoop): RunTrials, given the rules from the
    # clock's thread once the experiment folder exists, into TrialEvents; no per-trial graph.
    nodes, edges = _scope(_named("TaskLogic"))
    (run,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:RunTrials"]
    into = {label: a for a, b, label in edges if b == run}
    assert _kind(nodes[into["Source1"]]) == "MemberSelector" and nodes[into["Source1"]].findtext(W + "Selector") == "Value"
    (tick,) = [a for a, b, _ in edges if b == into["Source1"]]
    assert _kind(nodes[tick]) == "core:OnNextTick"
    assert [nodes[a].findtext(W + "Name") for a, b, label in edges if b == tick and label == "Source2"] == ["Timestamp"]
    rules = _upstream(edges, tick)
    assert {nodes[i].findtext(W + "Name") for i in rules if nodes[i].get(XSI) == "SubscribeSubject"} == {"TrialRules", "PathPrefix", "Timestamp"}
    assert [nodes[into[f"Source{k}"]].findtext(W + "Name") for k in range(2, 7)] == [
        "Timestamp", "WheelDistanceCm", "LickStateLeft", "LickStateRight", "Zapit.Events"]
    assert [nodes[b].findtext(W + "Name") for a, b, _ in edges if a == run] == ["TrialEvents"]
    # No nested graph: Zapit's commands are OptoTrials' (CoenRigs.Opto), given the rules.
    assert not [n for n in _named("TaskLogic").iter(W + "Expression") if n.get(XSI) in lint.PER_ELEMENT]


def test_the_task_is_checked_once_at_go_into_the_rules():
    # The one task check: CheckTaskAtGo builds TrialRules from the task, the stage, rig.yml and the Zapit bank the setup
    # loaded (Zapit.Bank) and whether ZapitDaq opened at launch (ZapitRig), both ConnectOptoForTask's, so TaskRules comes
    # after it, which comes after DomeHardware.
    assert TEXT.count('"ext:CheckTaskAtGo"') == 1
    top = [n.get("Path") or n.findtext(W + "Name") for n in ET.fromstring(TEXT).find(W + "Workflow").find(W + "Nodes")]
    assert top.index("CoenRigs.Blocks:DomeHardware.bonsai") < top.index(lint.CONNECT_OPTO_FOR_TASK) < top.index("TaskRules") < top.index("Audio")
    nodes, edges = _scope(_named("TaskRules"))
    (check,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:CheckTaskAtGo"]
    assert [(nodes[b].get(XSI), nodes[b].findtext(W + "Name")) for a, b, _ in edges if a == check] == [("rx:AsyncSubject", "TrialRules")]
    assert {nodes[i].findtext(W + "Name") for i in _upstream(edges, check) if nodes[i].get(XSI) == "SubscribeSubject"} == {
        "TaskText", "RigConfigs", "Zapit.Bank", "ZapitRig"}
    assert [nodes[a].findtext(W + "Name") for a, b, label in edges if b == check and label == "Source3"] == ["ZapitRig"]


def test_each_trial_event_reaches_its_hardware():
    assert _reached("Start") == {"Trial"}   # Trial at the trial's start; LogRngSeed reads Trial through its own subscription
    assert _reached("Stimulus") == {"StimulusTrial"}   # one subject, read by Display and Audio
    assert _reached("Update") == {"GratingAzimuthDeg"}
    assert _reached("StimulusOff") == {"StimulusOff"}   # once a trial (CoenRigs.Trials StimulusTiming): the grating hidden, the sound stopped
    assert TEXT.count("<Name>StimulusOff</Name>") == 4 and "GratingOff" not in TEXT   # one publisher, three readers (the grating, the sync square, the sound)
    assert _reached("Outcome") == {"TrialOutcomeEffects.bonsai", "PlayPenaltyFlash.bonsai"}   # the flash on the outcomes TrialOutcomeEffects passes on
    # Arm, Trigger and TriggerOff are OptoTrials' (its device's trials): no pick of them here.
    nodes, _ = _scope(_named("TaskLogic"))
    kinds = {n.find(W + "Combinator").findtext(TRL + "Kind") for n in nodes if _kind(n) == PICK}
    assert not kinds & {"Arm", "Trigger", "TriggerOff", "LaserCap"}


def test_every_spout_move_is_spout_commands_over_the_trial_events():
    # One path (lib-coen-rigs SpoutCommands on the trials' ISpoutTrial): trial 1's spouts out, the SpoutsIn cue and the outcome, none read from TaskConfig.
    nodes, edges = _scope(_named("TaskLogic"))
    senders = [i for i, n in enumerate(nodes) if n.get(XSI) == "MulticastSubject" and n.findtext(W + "Name") == "LickSpoutStage.Commands"]
    assert len(senders) == 1 and TEXT.count("LickSpoutStage.Commands") == 1
    (command,) = [a for a, b, _ in edges if b == senders[0]]
    assert _kind(nodes[command]) == "trl:SpoutCommands"
    assert [nodes[a].findtext(W + "Name") for a, b, _ in edges if b == command] == ["TrialEvents"]
    assert "TaskConfig" not in {n.findtext(W + "Name") for n in nodes if n.get(XSI) == "SubscribeSubject"}
    assert "SpoutMovements" not in TEXT and "SpoutsInCommand" not in TEXT


def test_the_carried_bias_offset_moves_the_base_once_with_the_rules_before_the_first_trial():
    # BiasStartMove (TrialRules.StartMove) off the rules RunTrials starts on (OnNextTick's), into LickSpoutStage.Moves as the bias moves.
    nodes, edges = _scope(_named("TaskLogic"))
    names = [n.findtext(W + "Name") for n in nodes]
    condition = names.index("BiasStartMove")
    assert nodes[condition].findtext("{clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions}Expression") == "StartMove != null"
    (rules,) = [a for a, b, _ in edges if b == condition]
    assert nodes[rules].findtext(W + "Selector") == "Value"
    assert [_kind(nodes[a]) for a, b, _ in edges if b == rules] == ["core:OnNextTick"]
    assert (rules, names.index("RunTrials"), "Source1") in edges
    (select,) = [b for a, b, _ in edges if a == condition]
    assert nodes[select].findtext(W + "Selector") == "StartMove"
    (send,) = [b for a, b, _ in edges if a == select]
    assert (nodes[send].get(XSI), names[send]) == ("MulticastSubject", "LickSpoutStage.Moves")


def test_the_opto_device_is_the_lab_s_three_includes():
    # CoenRigs.Opto (Pip, 30 Nov 2026): ConnectOptoForTask at the top level (ZapitDaq, opened by optogenetics.device, and
    # OptogeneticsExperiment), OptoTrials in TaskLogic (the rules to the device's trials, by TrialRules.OptoDevice) and
    # ConditionedTaskLogsOpto in Logging; none of the pieces they carry, and no switch of the task's own.
    for path, group in ((lint.CONNECT_OPTO_FOR_TASK, None), (lint.OPTO_TRIALS, "TaskLogic"), (lint.CONDITIONED_TASK_LOGS_OPTO, "Logging")):
        assert TEXT.count(f'Path="{path}"') == 1
        if group:
            assert [n for n in _scope(_named(group))[0] if n.get("Path") == path]
    for piece in (lint.ZAPIT_DAQ_FOR_TASK, lint.ZAPIT_DAQ_TRIALS, lint.TASK_LOGS_ZAPIT_DAQ,
                  "ZapitLogs.bonsai", "OptogeneticsSwitch", "<scr:Name>Zapit"):
        assert piece not in TEXT, piece
    # MATLAB Zapit is retired (2026): nothing of it is left, its includes, replies and switch included.
    assert "matlab" not in TEXT.lower() and "ZapitReplies" not in TEXT
    assert not [n for n in MAIN.iter(W + "Expression") if n.findtext(W + "Name") in lint.OPTO_SWITCHES and "Subject" in (n.get(XSI) or "")]
    nodes, edges = _scope(_named("TaskLogic"))
    (trials,) = [i for i, n in enumerate(nodes) if n.get("Path") == lint.OPTO_TRIALS]
    assert not [e for e in edges if trials in e[:2]], "OptoTrials subscribes TrialRules itself"
    # The loop reads ZapitDaq's events (Source6, test_task_logic_runs_the_trial_loop) and nothing more.
    (run,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:RunTrials"]
    assert sorted(label for a, b, label in edges if b == run) == [f"Source{k}" for k in range(1, 7)]
    assert lint.OPTO_EXPECTED_FILES in TEXT and "ZapitDaqTrialCommand" not in TEXT and "SetZapitTriggerLine" not in TEXT


def test_each_grating_starts_at_its_own_trial_s_azimuth():
    # GratingAzimuthDeg is a PublishSubject: the grating's LocationX is its trial's gratingAzimuthDeg (visualAzimuthDeg, 0 with no grating), then each lick's move.
    nodes, edges = _scope(_named("ShowGrating"))
    (location,) = [i for i, n in enumerate(nodes) if n.get(XSI) == "PropertyMapping" and 'Name="LocationX"' in ET.tostring(n, encoding="unicode")]
    (merge,) = [a for a, b, _ in edges if b == location]
    assert _kind(nodes[merge]) == "rx:Merge"
    sources = {label: a for a, b, label in edges if b == merge}
    assert nodes[sources["Source1"]].findtext(W + "Selector") == "gratingAzimuthDeg"
    assert nodes[sources["Source2"]].findtext(W + "Name") == "GratingAzimuthDeg"
    declared = next(n for n in _named("Declarations").iter(W + "Expression") if n.findtext("{clr-namespace:Bonsai.Reactive;assembly=Bonsai.Core}Name") == "GratingAzimuthDeg")
    assert declared.get(XSI) == "rx:PublishSubject"


def test_the_shared_blocks_replace_the_local_copies():
    for block in ("CoenRigs.Rigs:ReadLabRig.bonsai", "CoenRigs.Blocks:DomeHardware.bonsai",
                  lint.REWARDS, lint.CONNECT_OPTO_FOR_TASK,
                  "CoenRigs.Blocks:ExperimentLogs.bonsai", lint.LAUNCH_SETTINGS, lint.BACKGROUND_NOISE, lint.EXPERIMENT_RECORDS):
        assert f'Path="{block}"' in TEXT
    # The speakers and the projector are DomeHardware's (every task has background noise and a screen).
    assert lint.SPEAKER_MIXER not in TEXT and lint.PROJECTOR_DISPLAY not in TEXT
    assert not re.search(r'Path="Extensions\\', TEXT)
    assert not list((ROOT / "src" / "TaskLogic").glob("*.bonsai"))


def test_the_launch_properties():
    # No MissingCalibration: a reward valve without a calibration always stops the workflow.
    top = list(MAIN.find(W + "Workflow").find(W + "Nodes"))
    exposed = {p.get("Name") for n in top if n.get(XSI) == "ExternalizedMapping" for p in n.iter(W + "Property")}
    assert {"SubjectId", "SessionId", "TaskPath", "DisplayDevice", "ConfigRoot", "LaunchId", "LaserCeilingVolts"} == exposed
    assert lint.launch_id_problems(WORKFLOW) == []


def test_rewards_are_the_shared_include_s():
    # Rewards declares RewardRequests, gives the manual drops and delivers each reward (lib batch 2).
    assert lint.reward_problems(WORKFLOW) == []


def test_the_auditory_stimuli_are_the_tasks_own_files():
    """The 100 stimuli are in the repo (production av-dome keeps them in its LocalFiles), mono 16-bit
    at the mixer's 48 kHz: nothing put them in each rig's
    calibration folder, so the workflow stopped at Start on every rig."""
    import wave

    folder = ROOT / "src" / "sounds"
    shapes = set()
    for i in range(100):
        with wave.open(str(folder / f"filtered_pink_pulse_{i}.wav")) as w:
            shapes.add((w.getnchannels(), w.getsampwidth(), w.getframerate()))
    assert len(shapes) == 1
    assert shapes.pop()[:3] == (1, 2, 48000)
    assert r"<ext:Folder>sounds</ext:Folder>" in TEXT


def test_the_metrics_are_the_view_s():
    names = {c.findtext("{clr-namespace:CoenRigs.Control;assembly=CoenRigs.Control}Name") for c in MAIN.iter(W + "Combinator") if c.get(XSI) == "orcl:ReportMetric"}
    # The shared four are CoenRigs.Control's ReportTrialMetrics', once, at its default members, then laserOn: the
    # condition is set on every optogenetics trial, laser on or off, so the window tells a laser trial live by laserOn
    # (29 Nov 2026: "clear indication of trials where the laser should be ON").
    (shared,) = [c for c in MAIN.iter(W + "Combinator") if c.get(XSI) == "orcl:ReportTrialMetrics"]
    members = shared.findtext("{clr-namespace:CoenRigs.Control;assembly=CoenRigs.Control}Members").split(",")
    assert members == ["trialNumber", "trialType", "rewardOfferedUl", "laserCondition", "laserOn"] and not names & set(members)
    names |= set(members)
    assert names == {"trialNumber", "target", "trialType", "visualInitialAzimuthDeg", "auditoryInitialAzimuthDeg", "rewardOfferedUl", "laserCondition", "laserOn", "curriculumStage"}
    # Each is a trial log column, and so a name the lab's data dictionary has (schemas\trial-columns.yml).
    assert {"laserCondition", "laserOn"} <= set(yaml.safe_load((ROOT / "schemas" / "trial-columns.yml").read_text(encoding="utf-8")))


# The lab's rules for every workflow (coen_rigs.rigs.workflow_lint, one copy in lib-coen-rigs), the shared ones as
# workflow_checks' tests; test_the_hardware_is_the_lab_s_pieces below replaces the shared one, adding DomeHardware's devices.
WORKFLOW = lint.Workflow(ROOT)
globals().update(workflow_checks.tests(ROOT))

def test_zapit_is_the_shared_include_given_the_conditions_file():
    assert lint.zapit_include_problems(WORKFLOW) == []


def test_the_task_logs_are_the_shared_include():
    assert lint.task_logs_problems(WORKFLOW) == []


def test_every_file_the_workflow_writes_is_in_the_manifest_s_expected_files():
    assert lint.expected_files_problems(WORKFLOW) == []


def test_every_harp_delay_runs_on_the_timestamp_clock():
    _, off = lint.harp_delays_off_the_clock(WORKFLOW)
    assert off == []


def test_the_speakers_and_the_mixer_are_the_shared_block_s():
    # CoenRigs.Audio's SpeakerMixer loads the speakers and starts the mixer no sooner than 3 s after Start.
    assert lint.speaker_mixer_problems(WORKFLOW) == []


def test_every_sound_plays_at_the_task_file_s_level():
    # The stimulus set is checked at Go for the highest level any condition can draw, at every rate for the longest
    # duration: the whole rules into LevelAuditoryStimulusSet (TrialRules.MaxStimulusLevel, StimulusRatesHz, MaxStimulusSeconds).
    assert lint.sound_level_problems(WORKFLOW) == []
    nodes, edges = _scope(_named("Audio"))
    level = next(i for i, n in enumerate(nodes) if _kind(n) == "ext:LevelAuditoryStimulusSet")
    upstream = list(_upstream(edges, level))
    assert not any(_kind(nodes[a]) == "MemberSelector" for a in upstream)
    assert any(nodes[a].findtext(W + "Name") == "TrialRules" for a in upstream)


def test_the_background_noise_is_the_shared_include():
    # CoenRigs.Audio's BackgroundNoise: the noise equalised on every speaker at the lab's level from Ready. The noise is rig.yml's speakerArray.backgroundNoise.
    assert lint.background_noise_problems(WORKFLOW) == []


def test_the_stage_is_the_task_file_s_alone():
    # No TrainingStage parameter, include or subject: the stage is the task file's curriculum, which CheckTaskAtGo found
    # well formed; TaskRules publishes its code-version as CurriculumStage (from the TrialRules) and reports it as the metric curriculumStage.
    assert "TrainingStage" not in TEXT
    nodes, edges = _scope(_named("TaskRules"))
    (subject,) = [i for i, n in enumerate(nodes) if n.findtext(W + "Name") == "CurriculumStage"]
    (source,) = [a for a, b, _ in edges if b == subject]
    assert nodes[source].get(XSI) == "MemberSelector" and nodes[source].findtext(W + "Selector") == "CurriculumStage"
    (metric,) = [b for a, b, _ in edges if a == subject]
    assert nodes[metric].find(W + "Combinator").findtext("{clr-namespace:CoenRigs.Control;assembly=CoenRigs.Control}Name") == "curriculumStage"


def test_the_hardware_is_the_lab_s_pieces():
    # DomeHardware's pieces, one clock, Ready waiting for every stage they announce, MixerStarted included.
    assert lint.hardware_problems(WORKFLOW) == []
    # DomeHardware's devices, pinned: dropping one from the list fails here, not at the rig.
    assert lint.required_devices(WORKFLOW) == [
        ("TimestampGeneratorGen3-Main", "timestampGeneratorGen3"), ("BehaviorBoard-Main", "behaviorBoard"),
        ("LicketySplit-Left", "licketySplit"), ("LicketySplit-Right", "licketySplit"),
        ("StepperDriver-A", "stepperDriver"), ("StepperDriver-B", "stepperDriver"),
        ("Camera-Face", "camera"), ("Camera-Pupil", "camera"), ("Camera-Body", "camera")]


def test_no_device_is_opened_by_hand():
    assert lint.hand_opened_devices(WORKFLOW) == []


def test_no_wall_clock_wait_inside_task_logic():
    assert lint.wall_clock_waits(WORKFLOW) == []


def test_the_rng_seed_is_logged_at_trial_1s_start():
    # CoenRigs.Logging's LogRngSeed at TaskLogic's top level, given the rules' seed (TrialRules.Seed) at each trial's Start event.
    assert lint.rng_seed_problems(WORKFLOW) == []
    nodes, edges = lint.scope(WORKFLOW.named("TaskLogic"))
    (log,) = [i for i, n in enumerate(nodes) if n.get("Path") == lint.LOG_RNG_SEED]
    (seed,) = [a for a, b, _ in edges if b == log]
    assert nodes[seed].findtext(lint.W + "Selector") == "Item2.Seed"
    (latest,) = [a for a, b, _ in edges if b == seed]
    assert _kind(nodes[latest]) == "rx:WithLatestFrom"
    assert [nodes[a].findtext(W + "Name") for a, b, label in edges if b == latest and label == "Source2"] == ["TrialRules"]
    (source,) = [a for a, b, label in edges if b == latest and label == "Source1"]
    assert (nodes[source].get(XSI), nodes[source].findtext(W + "Name")) == ("SubscribeSubject", "Trial")
    assert not [i for i in lint.upstream(edges, seed) if _kind(nodes[i]) == PICK]   # its own Trial, not the Multicast's chain


def test_each_trial_s_sound_carries_its_sync_copy():
    # SelectAuditoryStimulus gives the mixer's buffer at the task's level, sync copy and all (CoenRigs.Audio SpeakerSet.Layout),
    # straight to the mixer's LoopStimulusSounds, which loops it until StopStimulusSounds, sent at each StimulusOff (the
    # trial loop's, once a trial: CoenRigs.Trials StimulusTiming); each sounding trial paired with the levelled set by
    # WithLatestFrom, no per-trial graph.
    nodes, edges = _scope(_named("Audio"))
    (select,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:SelectAuditoryStimulus"]
    assert [nodes[b].findtext(W + "Name") for a, b, _ in edges if a == select] == ["LoopStimulusSounds"]
    (stop,) = [i for i, n in enumerate(nodes) if _kind(n) == "MulticastSubject" and n.findtext(W + "Name") == "StopStimulusSounds"]
    assert [nodes[a].findtext(W + "Name") for a, b, _ in edges if b == stop] == ["StimulusOff"]
    (latest,) = [a for a, b, _ in edges if b == select]
    assert _kind(nodes[latest]) == "rx:WithLatestFrom"
    into = {label: nodes[a].findtext(W + "Name") for a, b, label in edges if b == latest}
    assert into == {"Source1": "AuditoryTrial?", "Source2": "StimulusSoundBuffers"}
    assert not [n for n in _named("Audio").iter(W + "Expression") if n.get(XSI) in lint.PER_ELEMENT]
    assert "Broadcast" not in TEXT and "ChannelActivation" not in TEXT and "PinkNoiseSync" not in TEXT


def test_the_zapit_camera_s_view_is_connect_for_task_zapit_daq_s():
    # lib-coen-rigs' ConnectForTaskZapitDaq (inside ConnectOptoForTask) publishes Camera-Zapit.Data on the recording's
    # scale, its one writer; the task neither declares nor multicasts it and has no view of its own.
    writers = [e for e in MAIN.iter(W + "Expression") if e.get(XSI) in {"rx:PublishSubject", "rx:BehaviorSubject", "rx:ReplaySubject", "rx:AsyncSubject", "MulticastSubject"}
               and "Camera-Zapit.Data" in {c.text for c in e}]
    assert writers == []
    assert "ZapitView" not in TEXT and "ZapitShownFrame" not in TEXT


def test_the_sync_square_is_the_lib_s():
    # lib-coen-rigs' ProjectorDisplay draws the square and declares SyncSquare (true white); the task only sends the level:
    # ShowGrating's output, in each Flicker tick black on the grating's on frames until StimulusOff, merged with white from Start
    # and at each StimulusOff. One multicast, at Display's top level behind a Merge with a BooleanProperty, which never
    # completes: a Bonsai 2.9 multicast passes its source's completion to the subject.
    scr = "{clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions}"
    assert "DrawQuad" not in TEXT
    assert not [e for e in MAIN.iter(W + "Expression") if e.get(XSI, "").startswith("rx:") and e.get(XSI, "").endswith("Subject")
                and e.findtext("{clr-namespace:Bonsai.Reactive;assembly=Bonsai.Core}Name") == "SyncSquare"]
    assert len([e for e in MAIN.iter(W + "Expression") if e.get(XSI) == "MulticastSubject" and e.findtext(W + "Name") == "SyncSquare"]) == 1
    nodes, edges = _scope(_named("ShowGrating"))
    (output,) = [i for i, n in enumerate(nodes) if n.get(XSI) == "WorkflowOutput"]
    (until,) = [a for a, b, _ in edges if b == output]
    assert _kind(nodes[until]) == "rx:TakeUntil"
    into = {label: a for a, b, label in edges if b == until}
    assert nodes[into["Source2"]].findtext(W + "Name") == "StimulusOff"
    assert nodes[into["Source1"]].findtext(scr + "Expression") == "!Item2"
    assert [nodes[a].findtext(W + "Name") for a, b, _ in edges if b == into["Source1"]] == ["Flicker"]
    nodes, edges = _scope(_named("Display"))
    names = [n.findtext(W + "Name") or n.findtext(scr + "Name") for n in nodes]
    (send,) = [i for i, n in enumerate(nodes) if n.get(XSI) == "MulticastSubject"]
    (merge,) = [a for a, b, _ in edges if b == send]
    assert _kind(nodes[merge]) == "rx:Merge"
    assert sorted(names[a] for a, b, _ in edges if b == merge) == ["ShowGrating", "WhiteAtStart", "WhiteAtStimulusOff"]
    start, off = names.index("WhiteAtStart"), names.index("WhiteAtStimulusOff")
    assert _kind(nodes[start]) == "BooleanProperty" and nodes[start].findtext(f"{W}Combinator/{W}Value") == "true"
    assert nodes[off].findtext(scr + "Expression") == "true"
    # StimulusOff sampled on DrawStimuli: on the render thread, as Flicker, so the white never crosses the last level.
    (sample,) = [a for a, b, _ in edges if b == off]
    assert _kind(nodes[sample]) == "rx:Sample"
    assert {label: names[a] for a, b, label in edges if b == sample} == {"Source1": "StimulusOff", "Source2": "DrawStimuli"}
