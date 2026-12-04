using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace CraftGate.Helpers
{
    /// <summary>GridLength 的像素值动画（WPF 没有内置 GridLengthAnimation）。</summary>
    public class GridLengthAnimation : AnimationTimeline
    {
        public override Type TargetPropertyType => typeof(GridLength);

        public GridLengthAnimation()
        {
        }

        public GridLengthAnimation(double to, Duration duration)
        {
            To = new GridLength(to, GridUnitType.Pixel);
            Duration = duration;
        }

        public GridLength? From { get; set; }
        public GridLength? To { get; set; }

        public IEasingFunction EasingFunction { get; set; }

        public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
        {
            GridLength from = From ?? (defaultOriginValue is GridLength gl ? gl : new GridLength(0));
            GridLength to = To ?? (defaultDestinationValue is GridLength gl2 ? gl2 : new GridLength(0));
            double p = animationClock.CurrentProgress ?? 0;
            if (EasingFunction != null) p = EasingFunction.Ease(p);
            double a = from.IsStar || from.IsAuto ? from.Value : from.Value;
            double b = to.IsStar || to.IsAuto ? to.Value : to.Value;
            return new GridLength(a + (b - a) * p, GridUnitType.Pixel);
        }

        protected override Freezable CreateInstanceCore() => new GridLengthAnimation();
    }
}
