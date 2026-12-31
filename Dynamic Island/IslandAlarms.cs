using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DockIsland
{
    sealed partial class IslandWindow
    {
        static readonly Brush AlarmCardFill = Paint("#111113");
        readonly StackPanel alarmListPanel = new StackPanel(), alarmEditor = new StackPanel();
        readonly Button[] alarmDayButtons = new Button[7];
        TimerWheel alarmHours, alarmMinutes, alarmPeriod;
        TextBlock alarmEditorHeading, alarmRepeatSummary;
        TextBox alarmName;
        IslandAlarm editingAlarm;
        int selectedDays;
        bool alarmReadFailed;

        void BuildAlarmPane()
        {
            alarmStatus = ToolStatus();
            if (!testing)
            {
                try { alarms.AddRange(IslandData.ReadAlarms(IslandData.FilePath("alarms.txt"))); }
                catch (IOException) { alarmReadFailed = true; alarmStatus.Text = "Could not read saved alarms."; }
                catch (UnauthorizedAccessException) { alarmReadFailed = true; alarmStatus.Text = "Could not access saved alarms."; }
            }

            var listHeading = new DockPanel { Margin = new Thickness(7, 3, 7, 7) };
            var add = AlarmEditorAction("+", "Add alarm", TimerButtonFill, TimerGauge.Accent, () => OpenAlarmEditor(null));
            add.IsEnabled = !alarmReadFailed;
            DockPanel.SetDock(add, Dock.Right);
            listHeading.Children.Add(add);
            listHeading.Children.Add(Label("Alarms", 16, White));
            alarmListPanel.Children.Add(listHeading);
            var alarmScroll = new IslandListScrollViewer(DarkVerticalScrollbarStyle, () => settings.Animation, 84) {
                Content = alarmItems, MaxHeight = 250, PanningMode = PanningMode.VerticalOnly,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            alarmListPanel.Children.Add(alarmScroll);
            alarmPane.Children.Add(alarmListPanel);

            alarmEditor.Margin = new Thickness(7, 2, 7, 0);
            var heading = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            var cancel = AlarmEditorAction("×", "Cancel alarm edit", NeutralButtonFill, White, CloseAlarmEditor);
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            var save = AlarmEditorAction("✓", "Save alarm", TimerButtonFill, TimerGauge.Accent, SaveAlarmEditor);
            save.HorizontalAlignment = HorizontalAlignment.Right;
            alarmEditorHeading = Label("New alarm", 15, White);
            alarmEditorHeading.HorizontalAlignment = HorizontalAlignment.Center;
            heading.Children.Add(alarmEditorHeading);
            heading.Children.Add(cancel);
            heading.Children.Add(save);
            alarmEditor.Children.Add(heading);

            alarmHours = new TimerWheel("", 11, 6, true, AnimateAlarmWheel,
                value => (value + 1).ToString(CultureInfo.CurrentCulture));
            alarmMinutes = new TimerWheel("", 59, 0, true, AnimateAlarmWheel,
                value => value.ToString("00", CultureInfo.CurrentCulture));
            alarmPeriod = new TimerWheel("", 1, 0, false, AnimateAlarmWheel,
                value => value == 0 ? "AM" : "PM");
            AutomationName(alarmHours, "Alarm hour");
            AutomationName(alarmMinutes, "Alarm minute");
            AutomationName(alarmPeriod, "Alarm period");
            foreach (var wheel in new[] { alarmHours, alarmMinutes, alarmPeriod }) wheel.KeyDown += SaveOnEnter;
            alarmEditor.Children.Add(BuildWheelPicker(alarmHours, alarmMinutes, alarmPeriod));

            var repeat = new StackPanel();
            var repeatHeading = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            alarmRepeatSummary = Label("Never", 12, Muted);
            alarmRepeatSummary.MaxWidth = 220;
            DockPanel.SetDock(alarmRepeatSummary, Dock.Right);
            repeatHeading.Children.Add(alarmRepeatSummary);
            repeatHeading.Children.Add(Label("Repeat", 13, White));
            repeat.Children.Add(repeatHeading);
            var weekdays = new UniformGrid { Rows = 1, Columns = 7 };
            var shortDays = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
            for (int day = 0; day < 7; day++)
            {
                int flag = 1 << day;
                var button = AlarmEditorAction(shortDays[day], "", NeutralButtonFill, White, () => {
                    selectedDays ^= flag;
                    RefreshRepeatDays();
                });
                ((TextBlock)button.Content).FontSize = 12;
                button.HorizontalAlignment = HorizontalAlignment.Center;
                alarmDayButtons[day] = button;
                weekdays.Children.Add(button);
            }
            repeat.Children.Add(weekdays);
            alarmEditor.Children.Add(new Border { Background = AlarmCardFill, CornerRadius = new CornerRadius(13),
                Padding = new Thickness(10, 8, 10, 8), Child = repeat });
            alarmName = ToolInput("Alarm name");
            alarmName.MaxLength = 64;
            alarmName.Background = Brushes.Transparent;
            alarmName.BorderThickness = new Thickness(0);
            alarmName.Padding = new Thickness(3, 1, 0, 1);
            alarmName.TextAlignment = TextAlignment.Right;
            alarmName.KeyDown += SaveOnEnter;
            var nameRow = new DockPanel();
            var nameCaption = Label("Label", 14, White);
            nameCaption.Margin = new Thickness(0, 0, 13, 0);
            DockPanel.SetDock(nameCaption, Dock.Left);
            nameRow.Children.Add(nameCaption);
            nameRow.Children.Add(alarmName);
            alarmEditor.Children.Add(new Border { Margin = new Thickness(0, 9, 0, 0), Child = nameRow,
                Background = Brushes.Black, BorderBrush = Paint("#343438"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 4, 11, 4) });
            alarmEditor.Visibility = Visibility.Collapsed;
            alarmPane.Children.Add(alarmEditor);
            alarmPane.Children.Add(alarmStatus);
            if (alarms.Count == 0 && String.IsNullOrEmpty(alarmStatus.Text)) OpenAlarmEditor(null);
        }

        bool AnimateAlarmWheel() { return !testing && settings.Animation; }

        static Button AlarmEditorAction(string text, string name, Brush fill, Brush ink, Action action)
        {
            var button = RoundTimerButton(text, name, fill, ink, action);
            button.Width = button.Height = 33;
            button.Margin = new Thickness(0);
            return button;
        }

        void SaveOnEnter(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            SaveAlarmEditor();
            e.Handled = true;
        }

        void OpenAlarmEditor(IslandAlarm alarm)
        {
            bool switchingViews = expanded && page == "Alarms" && alarmEditor.Visibility != Visibility.Visible;
            if (switchingViews) PrepareIslandTransition();
            editingAlarm = alarm;
            int minutes = alarm != null ? alarm.MinutesOfDay : (int)DateTime.Now.AddHours(1).TimeOfDay.TotalMinutes;
            SetAlarmWheels(minutes);
            alarmName.Text = alarm == null ? "Alarm" : alarm.Label;
            selectedDays = alarm == null ? 0 : alarm.RepeatDays;
            RefreshRepeatDays();
            alarmStatus.Text = "";
            alarmEditorHeading.Text = alarm == null ? "New alarm" : "Edit alarm";
            alarmListPanel.Visibility = Visibility.Collapsed;
            alarmEditor.Visibility = Visibility.Visible;
            if (switchingViews) ResizeIsland(requestedWidth);
        }

        void SetAlarmWheels(int minutes)
        {
            int hour = minutes / 60;
            alarmHours.SetValueDirect((hour + 11) % 12);
            alarmMinutes.SetValueDirect(minutes % 60);
            alarmPeriod.SetValueDirect(hour / 12);
        }

        int AlarmWheelMinutes()
        {
            return (((alarmHours.Value + 1) % 12) + alarmPeriod.Value * 12) * 60 + alarmMinutes.Value;
        }

        void CloseAlarmEditor()
        {
            bool switchingViews = expanded && page == "Alarms" && alarmEditor.Visibility == Visibility.Visible;
            if (switchingViews) PrepareIslandTransition();
            editingAlarm = null;
            alarmStatus.Text = "";
            alarmEditor.Visibility = Visibility.Collapsed;
            alarmListPanel.Visibility = Visibility.Visible;
            if (switchingViews) ResizeIsland(requestedWidth);
        }

        static string RepeatSummary(int days)
        {
            if (days == 0) return "Never";
            if (days == 127) return "Every day";
            var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
            return String.Join(", ", Enumerable.Range(0, 7).Where(day => (days & (1 << day)) != 0).Select(day => names[day]));
        }

        void RefreshRepeatDays()
        {
            var names = CultureInfo.CurrentCulture.DateTimeFormat.DayNames;
            for (int day = 0; day < alarmDayButtons.Length; day++)
            {
                var button = alarmDayButtons[day];
                var selected = (selectedDays & (1 << day)) != 0;
                button.Background = selected ? TimerButtonFill : NeutralButtonFill;
                ((TextBlock)button.Content).Foreground = selected ? TimerGauge.Accent : White;
                var description = names[day] + (selected ? ", repeats" : ", off");
                AutomationName(button, description);
                button.ToolTip = description;
            }
            alarmRepeatSummary.Text = RepeatSummary(selectedDays);
        }

        void SaveAlarmEditor()
        {
            int minutes = AlarmWheelMinutes();
            DateTime due;
            if (!IslandAlarm.TrySchedule(minutes, selectedDays, DateTime.UtcNow, TimeZoneInfo.Local, out due))
            {
                alarmStatus.Text = "Could not schedule that time.";
                return;
            }
            var alarm = new IslandAlarm { DueUtc = due, ScheduledMinutes = minutes, RepeatDays = selectedDays,
                Label = String.IsNullOrWhiteSpace(alarmName.Text) ? "Alarm" : alarmName.Text.Trim() };
            int index = alarms.IndexOf(editingAlarm);
            if (index < 0) alarms.Add(alarm);
            else alarms[index] = alarm;
            if (!SaveAlarms())
            {
                if (index < 0) alarms.Remove(alarm);
                else alarms[index] = editingAlarm;
                return;
            }
            if (editingAlarm != null) CancelAlarmCompletion(editingAlarm);
            CloseAlarmEditor();
            alarmStatus.Text = "Next alarm: " + AlarmLocalTime(due);
            RefreshAlarms();
        }

        void RemoveAlarm(IslandAlarm alarm)
        {
            int index = alarms.IndexOf(alarm);
            if (index < 0) return;
            alarms.RemoveAt(index);
            if (!SaveAlarms()) { alarms.Insert(index, alarm); return; }
            CancelAlarmCompletion(alarm);
            RefreshAlarms();
        }

        bool SaveAlarms()
        {
            if (testing) return true;
            if (alarmReadFailed)
            {
                alarmStatus.Text = "Could not access saved alarms.";
                return false;
            }
            try { IslandData.WriteAlarms(IslandData.FilePath("alarms.txt"), alarms); return true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            alarmStatus.Text = "Could not save alarms.";
            return false;
        }

        void RefreshAlarms()
        {
            alarmItems.Children.Clear();
            if (alarms.Count == 0)
            {
                alarmItems.Children.Add(new TextBlock { Text = "No alarms set.", Foreground = Muted, Margin = new Thickness(8, 4, 8, 3) });
                return;
            }
            foreach (var alarm in alarms.OrderBy(item => item.DueUtc))
            {
                var row = new DockPanel();
                var remove = PillActionButton("Remove", "Remove " + alarm.Label, NeutralButtonFill, White, () => RemoveAlarm(alarm));
                var edit = PillActionButton("Edit", "Edit " + alarm.Label, NeutralButtonFill, White, () => OpenAlarmEditor(alarm));
                remove.Width = 82;
                edit.Width = 61;
                edit.Margin = new Thickness(0, 0, 7, 0);
                DockPanel.SetDock(remove, Dock.Right);
                DockPanel.SetDock(edit, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(edit);
                var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                var title = Label(alarm.Label + "  ·  " + alarm.DueUtc.ToLocalTime().ToString("t"), 13, White);
                var repeat = Label(alarm.RepeatDays == 0 ? alarm.DueUtc.ToLocalTime().ToString("ddd") : RepeatSummary(alarm.RepeatDays), 11, Muted);
                title.TextTrimming = repeat.TextTrimming = TextTrimming.CharacterEllipsis;
                description.Children.Add(title);
                description.Children.Add(repeat);
                row.Children.Add(description);
                alarmItems.Children.Add(new Border { Background = AlarmCardFill, Padding = new Thickness(10, 6, 6, 6),
                    CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 5), Child = row });
            }
        }

        static string AlarmLocalTime(DateTime utc)
        {
            DateTime local = utc.ToLocalTime();
            return local.ToString("ddd") + ", " + local.ToString("t");
        }

        void CheckAlarms(DateTime now)
        {
            var due = alarms.Where(alarm => alarm.DueUtc <= now).ToList();
            if (due.Count == 0) return;
            var recent = due.Where(alarm => now - alarm.DueUtc <= TimeSpan.FromMinutes(5)).ToList();
            foreach (var alarm in due)
            {
                DateTime next;
                if (alarm.RepeatDays != 0 && IslandAlarm.TrySchedule(alarm.MinutesOfDay, alarm.RepeatDays, now, TimeZoneInfo.Local, out next))
                    alarm.DueUtc = next;
                else alarms.Remove(alarm);
            }
            bool saved = SaveAlarms();
            RefreshAlarms();
            if (recent.Count == 0) return;
            var message = recent.Count == 1 ? recent[0].Label : recent.Count + " alarms";
            if (saved) alarmStatus.Text = "Ringing: " + message;
            EnqueueCompletion(message, null, recent);
        }
    }
}
