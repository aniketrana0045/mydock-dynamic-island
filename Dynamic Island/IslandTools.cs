using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    sealed class ClipboardItem
    {
        public string Text;
        public BitmapSource Image;
        public DateTime Copied = DateTime.Now;
    }

    sealed class ClipboardHistory
    {
        readonly List<ClipboardItem> items = new List<ClipboardItem>();
        public IReadOnlyList<ClipboardItem> Items { get { return items; } }

        public void Add(ClipboardItem item)
        {
            items.RemoveAll(old => old == item || (item.Text != null && old.Text == item.Text));
            items.Insert(0, item);
            if (items.Count > 5) items.RemoveAt(5);
        }

        public void Clear() { items.Clear(); }
    }

    sealed class IslandAlarm
    {
        public DateTime DueUtc;
        public string Label;
        public int RepeatDays;
        public int ScheduledMinutes = -1;

        public int MinutesOfDay
        {
            get { return ScheduledMinutes < 0 ? (int)DueUtc.ToLocalTime().TimeOfDay.TotalMinutes : ScheduledMinutes; }
        }

        public static bool TrySchedule(int minutes, int repeatDays, DateTime nowUtc, TimeZoneInfo zone, out DateTime due)
        {
            due = default(DateTime);
            if (minutes < 0 || minutes >= 24 * 60 || repeatDays < 0 || repeatDays > 127) return false;
            var today = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date, DateTimeKind.Unspecified);
            for (int offset = 0; offset <= 14; offset++)
            {
                var candidate = today.AddDays(offset).AddMinutes(minutes);
                if (repeatDays != 0 && (repeatDays & (1 << (int)candidate.DayOfWeek)) == 0) continue;
                if (zone.IsInvalidTime(candidate)) continue;
                var utc = TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
                if (utc <= nowUtc) continue;
                due = utc;
                return true;
            }
            return false;
        }
    }

    static class IslandData
    {
        public static string FilePath(string name)
        {
            return Path.Combine(Path.GetDirectoryName(IslandSettings.FilePath), name);
        }

        public static void Write(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var pending = path + ".tmp";
            File.WriteAllText(pending, content, Encoding.UTF8);
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }

        public static List<IslandAlarm> ReadAlarms(string path)
        {
            var alarms = new List<IslandAlarm>();
            if (!File.Exists(path)) return alarms;
            foreach (var line in File.ReadLines(path))
            {
                var fields = line.Split('\t');
                long ticks;
                if ((fields.Length != 2 && fields.Length != 4) || !Int64.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                    || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                    continue;
                int minutes = -1, days = 0;
                if (fields.Length == 4 && (!Int32.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
                    || minutes >= 1440 || !Int32.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out days) || days > 127))
                    continue;
                try
                {
                    alarms.Add(new IslandAlarm { DueUtc = new DateTime(ticks, DateTimeKind.Utc),
                        Label = Encoding.UTF8.GetString(Convert.FromBase64String(fields[1])), ScheduledMinutes = minutes, RepeatDays = days });
                }
                catch (FormatException) { }
            }
            return alarms.OrderBy(alarm => alarm.DueUtc).ToList();
        }

        public static void WriteAlarms(string path, IEnumerable<IslandAlarm> alarms)
        {
            Write(path, String.Join(Environment.NewLine, alarms.Select(alarm =>
                alarm.DueUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "\t" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(alarm.Label)) + "\t" +
                alarm.MinutesOfDay.ToString(CultureInfo.InvariantCulture) + "\t" +
                alarm.RepeatDays.ToString(CultureInfo.InvariantCulture))));
        }
    }

    sealed partial class IslandWindow
    {
        const double ToolsWidth = 460;
        const double ClipboardCardSize = 80;
        const double ClipboardCardGap = 7;
        static readonly string[] ToolPages = { "Timer", "Alarms", "Clipboard", "Notes", "Music" };
        static readonly ControlTemplate ToolNavSkin = BuildToolNavSkin();
        static readonly ControlTemplate ClipboardButtonSkin = BuildClipboardButtonSkin();
        readonly ClipboardHistory clipboardHistory = new ClipboardHistory();
        readonly List<IslandAlarm> alarms = new List<IslandAlarm>();
        readonly StackPanel tools = new StackPanel(), toolNavigation = new StackPanel();
        readonly StackPanel clipboardPane = new StackPanel();
        readonly StackPanel clipboardItems = new StackPanel { Orientation = Orientation.Horizontal };
        readonly StackPanel alarmPane = new StackPanel(), alarmItems = new StackPanel();
        readonly StackPanel timerPane = new StackPanel();
        readonly Dictionary<string, RadioButton> toolButtons = new Dictionary<string, RadioButton>();
        TextBlock clipboardStatus, alarmStatus;
        string lastTool = "Timer";
        bool clipboardListening;
        int clipboardAttempts;
        uint clipboardSequence;
        IntPtr clipboardReturnWindow;

        static bool IsToolsPage(string targetPage) { return ToolPages.Contains(targetPage); }

        void BuildTools(UIElement timerControls)
        {
            toolNavigation.Background = Brushes.Black;
            toolNavigation.Margin = new Thickness(0, 8, 0, 5);
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            var destinations = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var tool in ToolPages)
            {
                string destination = tool;
                var button = new RadioButton { GroupName = "IslandTools" };
                SetToolNavIcon(button, ToolIcon(destination), destination == "Alarms" ? "Clock (Alarms)" : destination,
                    () => Expand(true, destination));
                toolButtons.Add(destination, button);
                destinations.Children.Add(button);
            }
            Grid.SetColumn(destinations, 1);
            bar.Children.Add(destinations);
            var settingsButton = new Button();
            SetToolNavIcon(settingsButton,
                "M 7.7,1.9 H 10.3 L 10.7,4 L 12.1,4.8 L 14.1,4 L 15.4,6.2 L 13.8,7.6 V 9.4 " +
                "L 15.4,10.8 L 14.1,13 L 12.1,12.2 L 10.7,13 L 10.3,15.1 H 7.7 L 7.3,13 " +
                "L 5.9,12.2 L 3.9,13 L 2.6,10.8 L 4.2,9.4 V 7.6 L 2.6,6.2 L 3.9,4 L 5.9,4.8 L 7.3,4 Z " +
                "M 11.15,8.5 A 2.15,2.15 0 1 1 6.85,8.5 A 2.15,2.15 0 1 1 11.15,8.5 Z",
                "Settings", () => Expand(true, "Settings"));
            var close = new Button();
            SetToolNavIcon(close, "M 5,5 L 13,13 M 13,5 L 5,13", "Close island panel", DismissPanel);
            var actions = Row(settingsButton, close);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(actions, 2);
            bar.Children.Add(actions);
            toolNavigation.Children.Add(bar);
            tools.Children.Add(toolNavigation);

            clipboardStatus = ToolStatus();
            var clear = PillActionButton("Clear history", "Clear island clipboard history", NeutralButtonFill, White, () => {
                clipboardHistory.Clear();
                clipboardSequence = WindowsDesktop.GetClipboardSequenceNumber();
                clipboardAttempts = 0;
                RefreshClipboard();
            });
            var expandClipboard = PillActionButton("Expand", "Open Windows Clipboard History (Windows+V)",
                NeutralButtonFill, White, OpenClipboardHistory);
            clear.Width = 125;
            clear.Margin = new Thickness(0, 0, 8, 0);
            var clipboardFooter = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(expandClipboard, Dock.Right);
            DockPanel.SetDock(clear, Dock.Right);
            clipboardFooter.Children.Add(expandClipboard);
            clipboardFooter.Children.Add(clear);
            clipboardFooter.Children.Add(clipboardStatus);
            clipboardPane.Children.Add(clipboardItems);
            clipboardPane.Children.Add(clipboardFooter);
            tools.Children.Add(clipboardPane);

            tools.Children.Add(BuildNotesPane());

            timerPane.Children.Add(timerControls);
            tools.Children.Add(timerPane);
            BuildAlarmPane();
            tools.Children.Add(alarmPane);
            tools.Children.Add(BuildMusicPane());
            details.Children.Add(tools);
            RefreshClipboard();
            RefreshAlarms();
        }

        static string ToolIcon(string destination)
        {
            switch (destination)
            {
                case "Clipboard":
                    return "M 6,4 H 4 Q 3,4 3,5 V 15 Q 3,16 4,16 H 14 Q 15,16 15,15 V 5 Q 15,4 14,4 H 12 " +
                        "M 7,2 H 11 Q 12,2 12,3 V 5 H 6 V 3 Q 6,2 7,2 Z M 6,9 H 12 M 6,12 H 11";
                case "Notes":
                    return "M 5,2 H 11 L 15,6 V 15 Q 15,16 14,16 H 4 Q 3,16 3,15 V 4 Q 3,2 5,2 Z " +
                        "M 11,2 V 6 H 15 M 6,9 H 12 M 6,12 H 11";
                case "Timer":
                    return "M 15,10 A 6,6 0 1 1 3,10 A 6,6 0 1 1 15,10 Z M 7,1 H 11 M 9,1 V 4 " +
                        "M 13.5,5.5 L 15,4 M 9,7 V 10 L 11.5,11";
                case "Music":
                    return "M 7,13 A 2.4,2 0 1 1 2.2,13 A 2.4,2 0 1 1 7,13 Z " +
                        "M 15,11 A 2.4,2 0 1 1 10.2,11 A 2.4,2 0 1 1 15,11 Z M 7,13 V 4 L 15,2 V 11 M 7,7 L 15,5";
                default:
                    return "M 15,9.5 A 6,6 0 1 1 3,9.5 A 6,6 0 1 1 15,9.5 Z M 9,6 V 9.5 L 11.5,11 " +
                        "M 2,4 L 5,1.5 M 13,1.5 L 16,4 M 5,15 L 4,17 M 13,15 L 14,17";
            }
        }

        static void SetToolNavIcon(ButtonBase button, string path, string name, Action click)
        {
            var geometry = Geometry.Parse(path);
            geometry.Freeze();
            button.Content = geometry;
            button.Template = ToolNavSkin;
            button.FocusVisualStyle = null;
            button.Width = 40;
            button.Height = 35;
            button.Cursor = Cursors.Hand;
            button.ToolTip = name;
            ToolTipService.SetInitialShowDelay(button, 400);
            AutomationName(button, name);
            button.Click += delegate { click(); };
        }

        static ControlTemplate BuildToolNavSkin()
        {
            const string markup = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""ButtonBase"">
  <Border Background=""Black"">
    <Path x:Name=""Glyph"" Data=""{TemplateBinding Content}"" Stroke=""#9B9B9F"" StrokeThickness=""1.45""
          StrokeLineJoin=""Round"" StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round""
          Width=""17"" Height=""17"" Stretch=""None"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" />
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Glyph"" Property=""Stroke"" Value=""#F0F0F2"" />
    </Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True"">
      <Setter TargetName=""Glyph"" Property=""Stroke"" Value=""White"" />
      <Setter TargetName=""Glyph"" Property=""StrokeThickness"" Value=""1.75"" />
    </Trigger>
    <Trigger Property=""Tag"" Value=""selected"">
      <Setter TargetName=""Glyph"" Property=""Stroke"" Value=""#FF9A45"" />
      <Setter TargetName=""Glyph"" Property=""Effect"">
        <Setter.Value>
          <DropShadowEffect Color=""#FF9A45"" ShadowDepth=""0"" BlurRadius=""7"" Opacity=""0.6"" />
        </Setter.Value>
      </Setter>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
        }

        TextBox ToolInput(string name)
        {
            var input = new TextBox { Background = Control, Foreground = White, CaretBrush = White, BorderBrush = Edge,
                FontSize = 14, MinHeight = 29, Padding = new Thickness(6, 2, 6, 2),
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationName(input, name);
            return input;
        }

        static TextBlock ToolStatus()
        {
            var text = Label("", 11, Muted);
            text.Margin = new Thickness(1, 4, 4, 0);
            text.TextWrapping = TextWrapping.Wrap;
            return text;
        }

        void ToggleTools()
        {
            if (expanded && IsToolsPage(page)) DismissPanel();
            else if (testing) Expand(true, lastTool);
            else Summon(lastTool);
        }

        double ToolsWidthFor(string targetPage)
        {
            if (targetPage == "Notes") return NotesWidth;
            if (targetPage == "Music" && spotifyWebViewOpen) return SpotifyMusicWidth;
            return ToolsWidth;
        }

        void SelectToolsPage()
        {
            bool active = IsToolsPage(page);
            if (active) lastTool = page;
            tools.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            tabs.Visibility = status.Visibility = active || page == "Search" ? Visibility.Collapsed : Visibility.Visible;
            clipboardPane.Visibility = page == "Clipboard" ? Visibility.Visible : Visibility.Collapsed;
            notesPane.Visibility = page == "Notes" ? Visibility.Visible : Visibility.Collapsed;
            timerPane.Visibility = page == "Timer" ? Visibility.Visible : Visibility.Collapsed;
            alarmPane.Visibility = page == "Alarms" ? Visibility.Visible : Visibility.Collapsed;
            musicPane.Visibility = expanded && page == "Music" ? Visibility.Visible : Visibility.Collapsed;
            if (musicPane.Visibility == Visibility.Visible)
            {
                if (!testing && spotifyWebViewOpen && spotifyEmbeddedPlayer != null)
                    spotifyEmbeddedPlayer.EnsureStarted();
                RenderMusicBookmark();
            }
            foreach (var tab in toolButtons)
            {
                bool selected = tab.Key == page;
                tab.Value.IsChecked = selected;
                tab.Value.Tag = selected ? "selected" : null;
            }
        }

        void SetClipboardListening()
        {
            if (testing || handle == IntPtr.Zero || clipboardListening) return;
            clipboardListening = WindowsDesktop.AddClipboardFormatListener(handle);
            clipboardAttempts = clipboardListening ? 3 : 0;
            if (!clipboardListening) clipboardStatus.Text = "Windows clipboard monitoring is unavailable.";
        }

        void TickTools(DateTime now)
        {
            if (clipboardListening && clipboardAttempts > 0) CaptureClipboard();
            if (notesDirty && now >= saveNotesAt) SaveNotes();
            CheckAlarms(now);
        }

        void StopTools()
        {
            if (clipboardListening) WindowsDesktop.RemoveClipboardFormatListener(handle);
            SaveNotes();
        }

        void CaptureClipboard()
        {
            clipboardAttempts--;
            uint sequence = WindowsDesktop.GetClipboardSequenceNumber();
            if (sequence == clipboardSequence) { clipboardAttempts = 0; return; }
            try
            {
                var data = Clipboard.GetDataObject();
                var item = new ClipboardItem();
                if (data != null && !ClipboardExcluded(data))
                {
                    BitmapSource bitmap = data.GetDataPresent(DataFormats.Bitmap) ? Clipboard.GetImage() : null;
                    if (bitmap == null && data.GetDataPresent("PNG", false))
                        bitmap = ReadClipboardPng(data.GetData("PNG", false));
                    if (bitmap != null)
                    {
                        double scale = Math.Min(1, 2560.0 / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
                        item.Image = scale < 1 ? new TransformedBitmap(bitmap, new ScaleTransform(scale, scale)) : bitmap;
                        if (item.Image.CanFreeze) item.Image.Freeze();
                    }
                    if (item.Image == null && data.GetDataPresent(DataFormats.UnicodeText))
                    {
                        string text = data.GetData(DataFormats.UnicodeText) as string;
                        if (!String.IsNullOrEmpty(text) && text.Length <= 1024 * 1024) item.Text = text;
                    }
                }
                if (sequence != WindowsDesktop.GetClipboardSequenceNumber()) return;
                clipboardSequence = sequence;
                clipboardAttempts = 0;
                if (item.Image == null && item.Text == null) return;
                clipboardHistory.Add(item);
                RefreshClipboard();
            }
            catch (ExternalException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { clipboardAttempts = 0; }
            catch (FormatException) { clipboardAttempts = 0; }
            catch (NotSupportedException) { clipboardAttempts = 0; }
            catch (InvalidOperationException) { clipboardAttempts = 0; }
        }

        static BitmapSource ReadClipboardPng(object value)
        {
            var bytes = value as byte[];
            using (var stream = bytes == null ? value as Stream : new MemoryStream(bytes, false))
            {
                if (stream == null) return null;
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
        }

        static bool ClipboardExcluded(IDataObject data)
        {
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false)) return true;
            if (!data.GetDataPresent("CanIncludeInClipboardHistory", false)) return false;
            var flag = data.GetData("CanIncludeInClipboardHistory", false);
            if (flag is int) return (int)flag == 0;
            if (flag is uint) return (uint)flag == 0;
            var bytes = flag as byte[];
            if (bytes != null && bytes.Length >= 4) return BitConverter.ToInt32(bytes, 0) == 0;
            using (var stream = flag as Stream)
            {
                if (stream == null) return true;
                var value = new byte[4];
                return stream.Read(value, 0, value.Length) != value.Length || BitConverter.ToInt32(value, 0) == 0;
            }
        }

        void RefreshClipboard()
        {
            clipboardItems.Children.Clear();
            foreach (var item in clipboardHistory.Items)
            {
                bool isImage = item.Image != null;
                int position = clipboardItems.Children.Count + 1;
                var card = ClipboardButton("", isImage ? "Copy image " + position : "Copy text " + position,
                    () => CopyHistoryItem(item));
                card.Width = card.Height = ClipboardCardSize;
                card.Padding = new Thickness(0);
                card.Margin = new Thickness(0, 0, position < clipboardHistory.Items.Count ? ClipboardCardGap : 0, 0);
                card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                card.VerticalContentAlignment = VerticalAlignment.Stretch;
                var sheet = new StackPanel { Margin = new Thickness(6, 4, 6, 0) };
                var heading = Label(isImage ? "Image" : "Text", 10, isImage ? White : Muted);
                heading.FontWeight = FontWeights.SemiBold;
                if (isImage)
                {
                    card.Background = new ImageBrush(item.Image) { Stretch = Stretch.UniformToFill };
                    var tag = new Border { Child = heading, Background = Paint("#CE000000"), CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(4, 1, 4, 1), HorizontalAlignment = HorizontalAlignment.Left };
                    sheet.Children.Add(tag);
                }
                else
                {
                    sheet.Children.Add(heading);
                    var preview = Label(item.Text.Length <= 225 ? item.Text : item.Text.Substring(0, 225) + "…", 10.5, White);
                    preview.Margin = new Thickness(0, 2, 0, 0);
                    preview.MaxHeight = 52;
                    preview.LineHeight = 12.5;
                    preview.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                    preview.TextWrapping = TextWrapping.Wrap;
                    sheet.Children.Add(preview);
                }
                card.Content = sheet;
                card.ToolTip = (isImage ? "Copy image" : "Copy text") + " · " + item.Copied.ToString("t");
                clipboardItems.Children.Add(card);
            }
            clipboardStatus.Text = clipboardHistory.Items.Count == 0 ? "Copy text or a screenshot to see it here." : "";
        }

        static Button ClipboardButton(string text, string name, Action click)
        {
            var button = ActionButton(text, name, click);
            button.Template = ClipboardButtonSkin;
            button.Background = Brushes.Black;
            button.Padding = new Thickness(9, 3, 9, 3);
            button.MinHeight = 29;
            return button;
        }

        static ControlTemplate BuildClipboardButtonSkin()
        {
            const string markup = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Frame"" Background=""{TemplateBinding Background}"" BorderBrush=""#343438""
          BorderThickness=""1"" Padding=""{TemplateBinding Padding}"" CornerRadius=""10"">
    <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                      VerticalAlignment=""{TemplateBinding VerticalContentAlignment}"" ClipToBounds=""True"" />
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Frame"" Property=""BorderBrush"" Value=""#77777D"" />
    </Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True"">
      <Setter TargetName=""Frame"" Property=""BorderBrush"" Value=""#A4A4AA"" />
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
        }

        void OpenClipboardHistory()
        {
            DismissPanel();
            WindowsDesktop.RestoreForegroundWindow(handle, clipboardReturnWindow);
            WindowsDesktop.Shortcut(Forms.Keys.V);
        }

        void CopyHistoryItem(ClipboardItem item)
        {
            try
            {
                var data = new DataObject();
                if (item.Image != null) data.SetImage(item.Image);
                else data.SetText(item.Text);
                data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]), false);
                Clipboard.SetDataObject(data, true);
                clipboardSequence = WindowsDesktop.GetClipboardSequenceNumber();
                item.Copied = DateTime.Now;
                clipboardHistory.Add(item);
                RefreshClipboard();
                clipboardStatus.Text = "Copied.";
            }
            catch (ExternalException) { clipboardStatus.Text = "The clipboard is busy. Try copying again."; }
        }

        void SeedToolsPreview()
        {
            var photo = new DrawingVisual();
            using (var drawing = photo.RenderOpen())
            {
                drawing.DrawRectangle(Paint("#283957"), null, new Rect(0, 0, 160, 100));
                drawing.DrawEllipse(Mint, null, new Point(111, 37), 18, 18);
                drawing.DrawRectangle(Control, null, new Rect(0, 65, 160, 35));
            }
            var bitmap = new RenderTargetBitmap(160, 100, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(photo);
            clipboardHistory.Add(new ClipboardItem { Text = "Bring the Monday checklist to the planning session." });
            clipboardHistory.Add(new ClipboardItem { Image = bitmap });
            clipboardHistory.Add(new ClipboardItem { Text = "Room 204, 10:30 AM" });
            clipboardHistory.Add(new ClipboardItem { Text = "Follow up on the draft after the review." });
            clipboardHistory.Add(new ClipboardItem { Image = bitmap });
            RefreshClipboard();
            SeedNotesPreview();
            alarms.Add(new IslandAlarm { DueUtc = DateTime.UtcNow.AddHours(2), Label = "Take a break" });
            RefreshAlarms();
        }
    }
}
