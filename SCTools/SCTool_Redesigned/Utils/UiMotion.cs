using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SCTool_Redesigned.Utils
{
    /// <summary>
    /// RSI Launcher-inspired aerospace GPU-accelerated motion helpers:
    /// taut Quartic/Quintic deceleration, micro-glide + subtle scale-settle, zero cartoonish bounce.
    /// </summary>
    internal static class UiMotion
    {
        private static readonly QuarticEase EaseOutQuart = CreateEase<QuarticEase>(EasingMode.EaseOut);
        private static readonly QuinticEase EaseOutQuint = CreateEase<QuinticEase>(EasingMode.EaseOut);
        private static readonly CubicEase EaseOutCubic = CreateEase<CubicEase>(EasingMode.EaseOut);
        private static readonly QuadraticEase EaseOutQuad = CreateEase<QuadraticEase>(EasingMode.EaseOut);

        private static T CreateEase<T>(EasingMode mode) where T : EasingFunctionBase, new()
        {
            var ease = new T { EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        /// <summary>
        /// RSI Launcher-style taut directional page transition:
        /// fast initial glide (+/-18px) + subtle scale lock-in (0.992 -> 1.0) + crisp fade over ~220ms.
        /// </summary>
        public static void AnimatePageEntrance(FrameworkElement? element, int direction = 1, double durationMs = 230)
        {
            if (element == null)
                return;

            var (scale, translate) = EnsureTransformPair(element);
            element.RenderTransformOrigin = new Point(0.5, 0.5);

            var duration = TimeSpan.FromMilliseconds(durationMs);
            var fadeDuration = TimeSpan.FromMilliseconds(Math.Max(150, durationMs * 0.78));

            var opacityAnim = new DoubleAnimation(0, 1, fadeDuration) { EasingFunction = EaseOutCubic };
            element.BeginAnimation(UIElement.OpacityProperty, opacityAnim);

            var scaleX = new DoubleAnimation(0.992, 1.0, duration) { EasingFunction = EaseOutQuart };
            var scaleY = new DoubleAnimation(0.992, 1.0, duration) { EasingFunction = EaseOutQuart };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);

            if (direction == 0)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = 0;
                var slideY = new DoubleAnimation(10, 0, duration) { EasingFunction = EaseOutQuart };
                translate.BeginAnimation(TranslateTransform.YProperty, slideY);
            }
            else
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
                double startX = direction > 0 ? 20 : -20;
                var slideX = new DoubleAnimation(startX, 0, duration) { EasingFunction = EaseOutQuint };
                translate.BeginAnimation(TranslateTransform.XProperty, slideX);
            }
        }

        /// <summary>
        /// Clean RSI-style content reveal (subtle horizontal or vertical glide + fade, optional stagger delay).
        /// </summary>
        public static void AnimateFadeIn(FrameworkElement? element, double durationMs = 200, double offsetY = 6, double delayMs = 0, double offsetX = 0)
        {
            if (element == null)
                return;

            var (_, translate) = EnsureTransformPair(element);
            var beginTime = TimeSpan.FromMilliseconds(delayMs);

            if (delayMs > 0)
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = 0;
            }

            var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs * 0.85))
            {
                BeginTime = beginTime,
                EasingFunction = EaseOutCubic
            };
            element.BeginAnimation(UIElement.OpacityProperty, opacityAnim);

            if (Math.Abs(offsetX) > 0.01)
            {
                var slideX = new DoubleAnimation(offsetX, 0, TimeSpan.FromMilliseconds(durationMs))
                {
                    BeginTime = beginTime,
                    EasingFunction = EaseOutQuart
                };
                translate.BeginAnimation(TranslateTransform.XProperty, slideX);
            }
            else
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = 0;
            }

            if (Math.Abs(offsetY) > 0.01)
            {
                var slideY = new DoubleAnimation(offsetY, 0, TimeSpan.FromMilliseconds(durationMs))
                {
                    BeginTime = beginTime,
                    EasingFunction = EaseOutQuart
                };
                translate.BeginAnimation(TranslateTransform.YProperty, slideY);
            }
            else
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
            }
        }

        /// <summary>
        /// Immediately sets Opacity while clearing any HoldEnd Opacity animation.
        /// </summary>
        public static void SetOpacityImmediate(UIElement? element, double opacity)
        {
            if (element == null)
                return;

            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = opacity;
        }

        /// <summary>
        /// Sleek aerospace HUD lock-in reveal (crisp Quartic scale-in + optional expanding pulse ring, no cartoon bounce).
        /// </summary>
        public static void AnimateHudLockIn(FrameworkElement? badge, FrameworkElement? pulseRing = null, double durationMs = 340)
        {
            if (badge == null)
                return;

            var (scale, _) = EnsureTransformPair(badge);
            badge.RenderTransformOrigin = new Point(0.5, 0.5);

            var duration = TimeSpan.FromMilliseconds(durationMs);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.84, 1.0, duration) { EasingFunction = EaseOutQuint });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.84, 1.0, duration) { EasingFunction = EaseOutQuint });
            badge.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs * 0.65)) { EasingFunction = EaseOutCubic });

            if (pulseRing != null)
            {
                var (ringScale, _) = EnsureTransformPair(pulseRing);
                pulseRing.RenderTransformOrigin = new Point(0.5, 0.5);
                var ringDuration = TimeSpan.FromMilliseconds(620);

                ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.9, 1.55, ringDuration) { EasingFunction = EaseOutQuart });
                ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.9, 1.55, ringDuration) { EasingFunction = EaseOutQuart });
                pulseRing.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.75, 0, ringDuration) { EasingFunction = EaseOutCubic });
            }
        }

        /// <summary>
        /// Immediately sets ProgressBar Value while clearing any HoldEnd Value animation.
        /// </summary>
        public static void SetProgressImmediate(ProgressBar? bar, double value)
        {
            if (bar == null)
                return;

            double clamped = Math.Max(bar.Minimum, Math.Min(bar.Maximum, value));
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = clamped;
        }

        /// <summary>
        /// Smoothly interpolates ProgressBar value changes.
        /// </summary>
        public static void AnimateProgress(ProgressBar? bar, double targetValue, double durationMs = 150)
        {
            if (bar == null)
                return;

            double clamped = Math.Max(bar.Minimum, Math.Min(bar.Maximum, targetValue));

            if (clamped <= bar.Minimum + 0.001)
            {
                bar.BeginAnimation(RangeBase.ValueProperty, null);
                bar.Value = clamped;
                return;
            }

            var anim = new DoubleAnimation(clamped, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = EaseOutCubic
            };
            bar.BeginAnimation(RangeBase.ValueProperty, anim);
        }

        /// <summary>
        /// Glides a laser-slim tab indicator bar horizontally with taut Quartic deceleration.
        /// </summary>
        public static void AnimateTabIndicator(FrameworkElement? indicator, double targetX, double targetWidth, bool instant = false)
        {
            if (indicator == null)
                return;

            var (_, translate) = EnsureTransformPair(indicator);

            if (instant)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                indicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                translate.X = targetX;
                indicator.Width = targetWidth;
                return;
            }

            var duration = TimeSpan.FromMilliseconds(210);
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, duration) { EasingFunction = EaseOutQuart });
            indicator.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(targetWidth, duration) { EasingFunction = EaseOutQuart });
        }

        /// <summary>
        /// Spins a refresh icon 360 degrees with crisp aerospace deceleration.
        /// </summary>
        public static void SpinOnce(FrameworkElement? icon, double durationMs = 420)
        {
            if (icon == null)
                return;

            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            var rotate = icon.RenderTransform as RotateTransform;
            if (rotate == null || rotate.IsFrozen)
            {
                rotate = new RotateTransform(0);
                icon.RenderTransform = rotate;
            }

            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = EaseOutQuart
            });
        }

        /// <summary>
        /// Subtle telemetry confirmation flash/scale when a selection or folder path updates.
        /// </summary>
        public static void PulseConfirm(FrameworkElement? element)
        {
            if (element == null)
                return;

            var (scale, _) = EnsureTransformPair(element);
            element.RenderTransformOrigin = new Point(0.5, 0.5);

            var anim = new DoubleAnimation(1.0, 1.012, TimeSpan.FromMilliseconds(95))
            {
                AutoReverse = true,
                EasingFunction = EaseOutQuad
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }

        /// <summary>
        /// Smoothly cross-fades an element's opacity (e.g. background crossfade).
        /// </summary>
        public static void AnimateOpacity(UIElement? element, double toOpacity, double durationMs = 240)
        {
            if (element == null)
                return;

            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(toOpacity, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = EaseOutCubic
            });
        }

        private static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransformPair(FrameworkElement element)
        {
            if (element.RenderTransform is TransformGroup group &&
                !group.IsFrozen &&
                group.Children.Count >= 2 &&
                group.Children[0] is ScaleTransform existingScale &&
                group.Children[1] is TranslateTransform existingTranslate &&
                !existingScale.IsFrozen &&
                !existingTranslate.IsFrozen)
            {
                return (existingScale, existingTranslate);
            }

            var scale = new ScaleTransform(1, 1);
            var translate = new TranslateTransform(0, 0);
            var newGroup = new TransformGroup();
            newGroup.Children.Add(scale);
            newGroup.Children.Add(translate);
            element.RenderTransform = newGroup;
            return (scale, translate);
        }
    }
}
