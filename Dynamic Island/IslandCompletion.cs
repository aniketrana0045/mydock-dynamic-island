using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DockIsland
{
    enum AlertAudioAction { None, Play, Loop, Stop }

    sealed class AlertAudioSequence
    {
        int remaining;
        bool looping;
        TimeSpan timerSpacing;
        public TimeSpan? Delay { get; private set; }

        public AlertAudioAction Start(bool isTimer, TimeSpan clipDuration)
        {
            looping = !isTimer;
            remaining = isTimer ? 2 : 0;
            timerSpacing = clipDuration + TimeSpan.FromSeconds(2);
            Delay = isTimer ? timerSpacing : TimeSpan.FromMinutes(5);
            return isTimer ? AlertAudioAction.Play : AlertAudioAction.Loop;
        }

        public AlertAudioAction Advance()
        {
            if (looping) { Cancel(); return AlertAudioAction.Stop; }
            if (remaining == 0) return AlertAudioAction.None;
            remaining--;
            Delay = remaining > 0 ? (TimeSpan?)timerSpacing : null;
            return AlertAudioAction.Play;
        }

        public void Cancel()
        {
            remaining = 0;
            looping = false;
            Delay = null;
        }
    }

    sealed partial class IslandWindow
    {
        const double CompletionWidth = 343;
        const string AlertResource = "DockIsland.Alert.wav";
        readonly Queue<CompletionNotice> completions = new Queue<CompletionNotice>();
        CompletionNotice currentCompletion;
        Border completionBanner;
        TextBlock completionTitle;
        Button repeatTimerButton;
        IInputElement completionFocus;
        SoundPlayer completionSound;
        TimeSpan alertClipDuration;
        readonly DispatcherTimer alertAudioTimer = new DispatcherTimer();
        readonly AlertAudioSequence alertAudio = new AlertAudioSequence();

        sealed class CompletionNotice
        {
            public string Label;
            public TimeSpan? RepeatDuration;
            public IReadOnlyList<IslandAlarm> Alarms;
            public bool Silent;
        }

        void BuildCompletionBanner()
        {
            alertAudioTimer.Tick += delegate {
                try { PlayAlertStep(alertAudio.Advance()); }
                catch (InvalidOperationException) { AlertPlaybackFailed(); }
                catch (IOException) { AlertPlaybackFailed(); }
            };
            var dismiss = CompletionButton("M 4,4 L 14,14 M 14,4 L 4,14", "Dismiss alert", White, NeutralButtonFill,
                DismissCompletion);
            repeatTimerButton = CompletionButton("M 14.5,5.5 A 6,6 0 1 0 15,11 M 14.5,5.5 L 10.4,5.5 M 14.5,5.5 L 14.5,1.8",
                "Repeat the same timer", TimerGauge.Accent, TimerButtonFill, RepeatCompletedTimer);
            repeatTimerButton.Margin = new Thickness(0, 0, 7, 0);
            var row = new DockPanel();
            DockPanel.SetDock(dismiss, Dock.Right);
            DockPanel.SetDock(repeatTimerButton, Dock.Right);
            row.Children.Add(dismiss);
            row.Children.Add(repeatTimerButton);
            completionTitle = Label("", 22, TimerGauge.Accent);
            completionTitle.FontWeight = FontWeights.Medium;
            completionTitle.Margin = new Thickness(4, 0, 9, 0);
            row.Children.Add(completionTitle);
            completionBanner = new Border { Background = Surface, BorderBrush = Paint("#272727"), BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 7, 9, 7), CornerRadius = new CornerRadius(29), Child = row,
                Visibility = Visibility.Collapsed };
            Grid.SetColumn(completionBanner, 1);
            alertLayout.Children.Add(completionBanner);
        }

        static Button CompletionButton(string path, string label, Brush ink, Brush fill, Action action)
        {
            var button = RoundTimerButton("", label, fill, ink, action);
            button.Content = ActivityIcon(path, ink, false, 19);
            button.Margin = new Thickness(0);
            return button;
        }

        void EnqueueCompletion(string label, TimeSpan? repeatDuration, IReadOnlyList<IslandAlarm> alarms = null)
        {
            var notice = new CompletionNotice { Label = label, RepeatDuration = repeatDuration, Alarms = alarms };
            if (!repeatDuration.HasValue && currentCompletion != null)
            {
                if (currentCompletion.RepeatDuration.HasValue)
                {
                    // An alarm rings at its scheduled time even if an earlier timer alert is still open.
                    currentCompletion.Silent = true;
                    completions.Enqueue(currentCompletion);
                    PresentCompletion(notice);
                }
                else
                {
                    if (alarms != null)
                        currentCompletion.Alarms = (currentCompletion.Alarms ?? new IslandAlarm[0]).Concat(alarms).Distinct().ToList();
                    currentCompletion.Label = currentCompletion.Alarms != null && currentCompletion.Alarms.Count > 1
                        ? currentCompletion.Alarms.Count + " alarms" : label;
                    completionTitle.Text = currentCompletion.Label;
                    StartCompletionPlayback(false);
                }
                return;
            }
            completions.Enqueue(notice);
            if (currentCompletion == null) ShowNextCompletion();
        }

        void ShowNextCompletion()
        {
            if (completions.Count == 0) return;
            PresentCompletion(completions.Dequeue());
        }

        void PresentCompletion(CompletionNotice notice)
        {
            PrepareIslandTransition();
            if (currentCompletion == null) completionFocus = IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            currentCompletion = notice;
            completionTitle.Text = currentCompletion.Label;
            repeatTimerButton.Visibility = currentCompletion.RepeatDuration.HasValue ? Visibility.Visible : Visibility.Collapsed;
            shell.Visibility = Visibility.Collapsed;
            completionBanner.Visibility = chargingShown ? Visibility.Collapsed : Visibility.Visible;
            alertLayout.Visibility = Visibility.Visible;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
            if (!notice.Silent) StartCompletionPlayback(notice.RepeatDuration.HasValue);
        }

        void DismissCompletion()
        {
            if (currentCompletion == null) return;
            PrepareIslandTransition();
            CancelCompletionPlayback();
            currentCompletion = null;
            completionBanner.Visibility = Visibility.Collapsed;
            if (!ShowingAlertBubbles) alertLayout.Visibility = Visibility.Collapsed;
            shell.Visibility = ShowingAlertBubbles ? Visibility.Collapsed : Visibility.Visible;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
            if (completionFocus != null && IsActive) Keyboard.Focus(completionFocus);
            completionFocus = null;
            ShowNextCompletion();
        }

        void RepeatCompletedTimer()
        {
            if (currentCompletion == null || !currentCompletion.RepeatDuration.HasValue) return;
            var duration = currentCompletion.RepeatDuration.Value;
            CancelTimerCompletion();
            countdown.Start(duration);
            Render();
        }

        void CancelTimerCompletion()
        {
            CancelCompletionNotices(notice => notice.RepeatDuration.HasValue);
        }

        void CancelAlarmCompletion(IslandAlarm alarm)
        {
            CancelCompletionNotices(notice => notice.Alarms != null && notice.Alarms.Contains(alarm));
        }

        void CancelCompletionNotices(Func<CompletionNotice, bool> matches)
        {
            int count = completions.Count;
            for (int i = 0; i < count; i++)
            {
                var notice = completions.Dequeue();
                if (!matches(notice)) completions.Enqueue(notice);
            }
            if (currentCompletion != null && matches(currentCompletion)) DismissCompletion();
        }

        void StartCompletionPlayback(bool isTimer)
        {
            if (testing) return;
            CancelCompletionPlayback();
            completionTitle.ToolTip = null;
            try
            {
                if (completionSound == null)
                {
                    completionSound = LoadCompletionSound();
                    alertClipDuration = ReadAlertDuration(completionSound.Stream);
                }
                PlayAlertStep(alertAudio.Start(isTimer, alertClipDuration));
            }
            catch (InvalidOperationException) { AlertPlaybackFailed(); }
            catch (IOException) { AlertPlaybackFailed(); }
            catch (TimeoutException) { AlertPlaybackFailed(); }
        }

        void PlayAlertStep(AlertAudioAction action)
        {
            alertAudioTimer.Stop();
            switch (action)
            {
                case AlertAudioAction.Play: completionSound.Play(); break;
                case AlertAudioAction.Loop: completionSound.PlayLooping(); break;
                case AlertAudioAction.Stop: completionSound.Stop(); break;
            }
            if (!alertAudio.Delay.HasValue) return;
            alertAudioTimer.Interval = alertAudio.Delay.Value;
            alertAudioTimer.Start();
        }

        void AlertPlaybackFailed()
        {
            CancelCompletionPlayback();
            completionTitle.ToolTip = "Could not play the guitar alert.";
        }

        void CancelCompletionPlayback()
        {
            alertAudioTimer.Stop();
            alertAudio.Cancel();
            if (completionSound != null) completionSound.Stop();
        }

        internal static TimeSpan ReadAlertDuration(Stream audio)
        {
            long originalPosition = audio.Position;
            try
            {
                using (var reader = new BinaryReader(audio, Encoding.ASCII, true))
                {
                    audio.Position = 0;
                    if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("Expected a RIFF WAV.");
                    reader.ReadUInt32();
                    if (reader.ReadUInt32() != 0x45564157) throw new InvalidDataException("Expected a WAV header.");
                    uint bytesPerSecond = 0, dataBytes = 0;
                    while (audio.Position + 8 <= audio.Length)
                    {
                        uint id = reader.ReadUInt32();
                        uint size = reader.ReadUInt32();
                        long end = audio.Position + size;
                        if (end > audio.Length) throw new InvalidDataException("Truncated WAV chunk.");
                        if (id == 0x20746D66 && size >= 16)
                        {
                            audio.Position += 8;
                            bytesPerSecond = reader.ReadUInt32();
                        }
                        else if (id == 0x61746164) dataBytes = size;
                        if (bytesPerSecond > 0 && dataBytes > 0)
                            return TimeSpan.FromSeconds((double)dataBytes / bytesPerSecond);
                        audio.Position = end + (size & 1u);
                    }
                }
                throw new InvalidDataException("Could not determine WAV duration.");
            }
            finally { audio.Position = originalPosition; }
        }

        internal static SoundPlayer LoadCompletionSound()
        {
            using (var source = typeof(IslandWindow).Assembly.GetManifestResourceStream(AlertResource))
            {
                if (source == null) throw new InvalidOperationException("The bundled alert sound is missing.");
                var copy = new MemoryStream();
                source.CopyTo(copy);
                copy.Position = 0;
                var player = new SoundPlayer(copy);
                try { player.Load(); return player; }
                catch { player.Dispose(); throw; }
            }
        }

        void StopCompletionSound()
        {
            CancelCompletionPlayback();
            if (completionSound == null) return;
            completionSound.Stream.Dispose();
            completionSound.Dispose();
            completionSound = null;
        }
    }
}
