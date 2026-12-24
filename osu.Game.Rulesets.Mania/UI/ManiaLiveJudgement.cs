// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using osu.Framework.Latency;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Mania.UI
{
    internal sealed class ManiaLiveJudgement : LiveJudgement<ManiaAction>
    {
        private readonly record struct NoteState(HitResult Head, bool Holding = false, bool Broken = false, bool Finished = false);

        private sealed class NoteTarget(Target head, Target? tail, NoteState initial)
        {
            public readonly Target Head = head;
            public readonly Target? Tail = tail;
            public readonly NoteState Initial = initial;
            public NoteState State;
        }

        private readonly Dictionary<ManiaAction, List<NoteTarget>> columns = [];

        public ManiaLiveJudgement(ManiaInputManager manager, ManiaPlayfield playfield, Frame frame)
            : base(manager, frame)
        {
            for (int i = 0; i < playfield.TotalColumns; i++)
            {
                var column = playfield.GetColumn(i);
                var notes = new List<NoteTarget>();
                foreach (var obj in column.HitObjectContainer.AliveObjects)
                {
                    switch (obj)
                    {
                        case DrawableNote note:
                            notes.Add(new NoteTarget(frame.Capture(note), null, new NoteState(note.Result.Type)));
                            break;

                        case DrawableHoldNote hold:
                            // A re-grab can change holding without emitting a score.
                            if (!hold.AllJudged) frame.KeysChangeTargets = true;
                            var state = new NoteState(hold.Head.Result.Type, hold.Result.LatestHoldState, hold.Body.HasHoldBreak, hold.Tail.Judged);
                            var head = frame.Capture(hold.Head);
                            var tail = frame.Capture(hold.Tail, TailNote.RELEASE_WINDOW_LENIENCE, isRelease: true);
                            notes.Add(new NoteTarget(head, tail, state));
                            frame.CheckAfter(hold, tail.Deadline);
                            break;
                    }
                }

                columns[column.Action.Value] = notes;
            }
        }

        protected override void Reset()
        {
            foreach (var notes in columns.Values)
                foreach (var note in notes)
                    note.State = note.Initial;
        }

        protected override Decision? Judge(GameplayButton button, ManiaAction action)
        {
            if (!columns.TryGetValue(action, out var notes)) return null;

            for (int i = 0; i < notes.Count; i++)
            {
                var note = notes[i];
                if (note.State.Finished) continue;
                if (button.Time > (note.Tail ?? note.Head).Deadline) continue;
                if (button.Time > note.Head.Deadline && note.State.Head == HitResult.None)
                    note.State = note.State with { Head = HitResult.Miss };

                if (!button.Pressed)
                {
                    if (note.Tail is not { } tail || !note.State.Holding) continue;

                    var grade = tail.Windows.ResultFor((button.Time - tail.StartTime) / TailNote.RELEASE_WINDOW_LENIENCE);
                    grade = DrawableHoldNoteTail.CapRelease(grade, !note.State.Head.IsHit() || note.State.Broken);
                    note.State = note.State with { Holding = false, Broken = !grade.IsHit(), Finished = grade != HitResult.None };
                    return new Decision(tail.Object, button.Time, grade);
                }

                if (!OrderedHitPolicy.IsHittable(button.Time, i + 1 < notes.Count ? notes[i + 1].Head.StartTime : null))
                    continue;

                double offset = button.Time - note.Head.StartTime;
                if (note.Tail is { } end)
                {
                    // Starting/re-grabbing a hold does not receive release lenience.
                    if (!end.Windows.CanBeHit(button.Time - end.StartTime)) continue;
                    if (offset >= -note.Head.Windows.WindowFor(HitResult.Miss))
                        note.State = note.State with { Holding = true };
                }

                if (note.State.Head != HitResult.None) continue;
                var result = note.Head.Windows.ResultFor(offset);
                if (result == HitResult.None) continue;

                note.State = note.State with { Head = result };
                if (result.IsHit())
                {
                    for (int prior = 0; prior < i; prior++)
                    {
                        var previous = notes[prior];
                        if ((previous.Tail ?? previous.Head).StartTime >= note.Head.StartTime) break;
                        previous.State = previous.State with { Finished = true };
                    }
                }

                return note.Head.At(button.Time, result);
            }

            return null;
        }
    }
}
