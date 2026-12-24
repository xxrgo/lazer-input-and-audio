// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Localisation;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osuTK;

namespace osu.Game.Overlays.Settings.Sections
{
    internal sealed partial class ExperimentPair : CompositeDrawable, IFormControl
    {
        private readonly LatencyOption option;
        private readonly LatencyProfiles profiles;
        private readonly SwitchButton first = new SwitchButton { ExpandOnCurrent = false };
        private readonly SwitchButton second = new SwitchButton { ExpandOnCurrent = false };
        private readonly OsuSpriteText a;
        private readonly OsuSpriteText b;
        private bool updating;
        internal SwitchButton A => first;
        internal SwitchButton B => second;

        internal ExperimentPair(LatencyOption option, LatencyProfiles profiles)
        {
            this.option = option;
            this.profiles = profiles;
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            InternalChildren = new Drawable[]
            {
                new FormControlBackground(),
                new Container
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    Padding = new MarginPadding { Left = 12, Right = 164, Vertical = 18 },
                    Child = new FormFieldCaption { Caption = option.Title, TooltipText = option.Description },
                },
                new FillFlowContainer
                {
                    AutoSizeAxes = Axes.Both,
                    Anchor = Anchor.CentreRight,
                    Origin = Anchor.CentreRight,
                    Margin = new MarginPadding { Right = 12 },
                    Spacing = new Vector2(16, 0),
                    Direction = FillDirection.Horizontal,
                    Children = new Drawable[] { column("A", first, out a), column("B", second, out b) }
                }
            };

            first.Current.ValueChanged += value => changed(false, value.NewValue);
            second.Current.ValueChanged += value => changed(true, value.NewValue);
        }

        private static Drawable column(string label, SwitchButton toggle, out OsuSpriteText caption)
            => new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new Vector2(0, 4),
                Children = new Drawable[]
                {
                    caption = new OsuSpriteText
                    {
                        Anchor = Anchor.TopCentre, Origin = Anchor.TopCentre, Text = label,
                        Font = OsuFont.GetFont(size: 14, weight: FontWeight.Bold),
                    },
                    toggle.With(t => t.Anchor = t.Origin = Anchor.TopCentre)
                }
            };

        private void changed(bool slotB, bool enabled)
        {
            if (updating) return;
            var mask = slotB ? profiles.B : profiles.A;
            profiles.Edit(slotB, enabled ? mask | option.Bit : mask & ~option.Bit);
            ValueChanged?.Invoke();
        }

        public void Refresh()
        {
            updating = true;
            bool firstOn = profiles.A.HasFlag(option.Bit);
            bool secondOn = profiles.B.HasFlag(option.Bit);
            first.Current.Value = firstOn;
            second.Current.Value = secondOn;
            a.Alpha = profiles.SelectedB ? .55f : 1f;
            b.Alpha = profiles.SelectedB ? 1f : .55f;
            updating = false;
        }

        public event Action? ValueChanged;
        public bool IsDefault => first.Current.IsDefault && second.Current.IsDefault;
        public void SetDefault()
        {
            profiles.Edit(false, profiles.A & ~option.Bit);
            profiles.Edit(true, profiles.B & ~option.Bit);
        }
        public bool IsDisabled => false;
        public float MainDrawHeight => DrawHeight;
        public IEnumerable<LocalisableString> FilterTerms => [option.Title, option.Description, option.Group, "A/B"];
    }
}
