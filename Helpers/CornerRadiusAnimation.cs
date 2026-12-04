using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace CraftGate.Helpers
{
    /// <summary>CornerRadius 的缓动动画（WPF 没有内置 CornerRadiusAnimation）。</summary>
    public class CornerRadiusAnimation : AnimationTimeline
    {
        public override Type TargetPropertyType => typeof(CornerRadius);

        public CornerRadiusAnimation()
        {
            // 无参构造给XAML用
        }

        public CornerRadiusAnimation(CornerRadius to, Duration duration)
        {
            To = to;
            Duration = duration;
        }

        public CornerRadius? From { get; set; }
        public CornerRadius? To { get; set; }

        public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
        {
            CornerRadius from = From ?? (defaultOriginValue is CornerRadius cr ? cr : new CornerRadius(0));
            CornerRadius to = To ?? (defaultDestinationValue is CornerRadius cr2 ? cr2 : new CornerRadius(0));
            double p = animationClock.CurrentProgress ?? 0;
            // EasingFunction 由基类动画时钟处理不了，这里手动套用
            if (EasingFunction != null) p = EasingFunction.Ease(p);
            return new CornerRadius(
                Lerp(from.TopLeft, to.TopLeft, p),
                Lerp(from.TopRight, to.TopRight, p),
                Lerp(from.BottomRight, to.BottomRight, p),
                Lerp(from.BottomLeft, to.BottomLeft, p));
        }

        private static double Lerp(double a, double b, double p) => a + (b - a) * p;

        public IEasingFunction EasingFunction { get; set; }

        protected override Freezable CreateInstanceCore() => new CornerRadiusAnimation();
    }
}
