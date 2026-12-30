using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DockIsland
{
    sealed class IslandNote
    {
        public string Text = "";
        public DateTime ModifiedUtc;

        public void GetPreview(out string title, out string preview)
        {
            using (var lines = new StringReader(Text))
            {
                title = ReadNonemptyLine(lines) ?? "Untitled";
                preview = ReadNonemptyLine(lines) ?? "No additional text";
            }
        }

        static string ReadNonemptyLine(StringReader lines)
        {
            string line;
            while ((line = lines.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length != 0) return line.Length > 160 ? line.Substring(0, 160) + "…" : line;
            }
            return null;
        }
    }

    static class NotesStore
    {
        const string Header = "MyDockNotes/1";

        public static List<IslandNote> Read(string path, string legacyPath)
        {
            var notes = new List<IslandNote>();
            if (!File.Exists(path))
            {
                if (File.Exists(legacyPath))
                {
                    string original = File.ReadAllText(legacyPath);
                    if (original.Length != 0)
                        notes.Add(new IslandNote { Text = original, ModifiedUtc = File.GetLastWriteTimeUtc(legacyPath) });
                }
                return notes;
            }

            using (var reader = File.OpenText(path))
            {
                if (reader.ReadLine() != Header) throw new InvalidDataException("Unrecognized notes format.");
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int tab = line.IndexOf('\t');
                    long ticks;
                    if (tab < 0 || !Int64.TryParse(line.Substring(0, tab), NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                        || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                        throw new InvalidDataException("A saved note has an invalid date.");
                    try
                    {
                        notes.Add(new IslandNote { ModifiedUtc = new DateTime(ticks, DateTimeKind.Utc),
                            Text = Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(tab + 1))) });
                    }
                    catch (FormatException ex) { throw new InvalidDataException("A saved note could not be read.", ex); }
                }
            }
            return notes;
        }

        public static void Write(string path, IEnumerable<IslandNote> notes)
        {
            var file = new StringBuilder(Header);
            foreach (var note in notes)
            {
                file.AppendLine();
                file.Append(note.ModifiedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                file.Append('\t');
                file.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(note.Text)));
            }
            IslandData.Write(path, file.ToString());
        }
    }

    sealed class IslandListScrollViewer : ScrollViewer
    {
        readonly Style scrollbarStyle;
        internal Func<bool> Animate { get; set; }
        readonly double wheelStep;
        long scrollFrame;
        double scrollPosition, scrollTarget, scrollVelocity;

        public IslandListScrollViewer() : this(null, () => true, 100) { }

        internal IslandListScrollViewer(Style scrollbarStyle, Func<bool> animate, double wheelStep)
        {
            this.scrollbarStyle = scrollbarStyle;
            Animate = animate;
            this.wheelStep = wheelStep;
            UseLayoutRounding = false;
            PreviewMouseDown += delegate { StopScroll(); };
            PreviewTouchDown += delegate { StopScroll(); };
            IsVisibleChanged += delegate { if (!IsVisible) StopScroll(); };
            Unloaded += delegate { StopScroll(); };
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            var bar = GetTemplateChild("PART_VerticalScrollBar") as ScrollBar;
            if (bar == null || scrollbarStyle == null) return;
            bar.Style = scrollbarStyle;
            bar.MinWidth = 0;
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            if (e.Handled || ScrollableHeight <= 0 || !Animate() || !SystemParameters.ClientAreaAnimation)
            {
                base.OnPreviewMouseWheel(e);
                return;
            }
            if (scrollFrame == 0)
            {
                scrollPosition = scrollTarget = VerticalOffset;
                scrollVelocity = 0;
                scrollFrame = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += AnimateScroll;
            }
            scrollTarget = ClampOffset(scrollTarget - e.Delta * wheelStep / 120);
            e.Handled = true;
        }

        void AnimateScroll(object sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            if (now <= scrollFrame) return;
            double elapsed = Math.Min(.05, (double)(now - scrollFrame) / Stopwatch.Frequency);
            scrollFrame = now;
            scrollTarget = ClampOffset(scrollTarget);
            double before = scrollPosition - scrollTarget;
            IslandWindow.StepScrollMotion(ref scrollPosition, ref scrollVelocity, scrollTarget, 15, elapsed);
            double remaining = scrollPosition - scrollTarget;
            if (!Animate() || !SystemParameters.ClientAreaAnimation || before * remaining < 0
                || (Math.Abs(remaining) < .25 && Math.Abs(scrollVelocity) < 2))
            {
                scrollPosition = scrollTarget;
                StopScroll();
            }
            ScrollToVerticalOffset(ClampOffset(scrollPosition));
        }

        double ClampOffset(double offset) { return Math.Max(0, Math.Min(offset, ScrollableHeight)); }

        internal void StopScroll()
        {
            if (scrollFrame == 0) return;
            CompositionTarget.Rendering -= AnimateScroll;
            scrollFrame = 0;
            scrollVelocity = 0;
        }
    }

    sealed partial class IslandWindow
    {
        const double NotesSide = 352;
        const double NotesWidth = NotesSide + 26;
        const double NotesRowHeight = 50;
        const int NotesVisibleRows = 5;
        static readonly Brush NotesDivider = Paint("#27272B");
        static readonly Brush NotesQuiet = Paint("#9A9AA2");
        static readonly Brush NotesDeleteInk = Paint("#EC4B35");
        static readonly ControlTemplate NotesRowSkin = BuildNotesRowSkin();
        static readonly Style DarkVerticalScrollbarStyle = BuildDarkVerticalScrollbarStyle();
        const string NotesTrashIcon = "M 2,4 H 16 M 6,4 L 7.2,2 H 10.8 L 12,4 M 3.5,4 V 15 Q 3.5,16 4.5,16 H 13.5 Q 14.5,16 14.5,15 V 4 M 7,7 V 13 M 11,7 V 13";
        readonly List<IslandNote> notes = new List<IslandNote>();
        readonly DockPanel notesPane = new DockPanel { Width = NotesSide, Height = NotesSide, HorizontalAlignment = HorizontalAlignment.Center };
        readonly StackPanel notesRows = new StackPanel();
        Border notesListFrame;
        ScrollViewer notesList;
        DockPanel notesEditorView;
        TextBlock notesStatus, notesHeading;
        TextBox noteEditor;
        Button noteBack, addNote;
        IslandNote openNote;
        bool notesDirty, loadingNote, notesReadFailed, notesDeletePromptOpen;
        DateTime saveNotesAt;

        UIElement BuildNotesPane()
        {
            notesPane.Background = Brushes.Black;

            var heading = new DockPanel { Margin = new Thickness(12, 0, 5, 8) };
            addNote = PillActionButton("+", "Add note", NeutralButtonFill, White, () => OpenNote(new IslandNote()));
            addNote.Width = addNote.Height;
            ((TextBlock)addNote.Content).FontSize = 23;
            noteBack = NotesIcon("‹", "Back to notes list", () => { SaveNotes(); ShowNotesList(); });
            notesHeading = Label("Notes", 25, White);
            notesHeading.FontWeight = FontWeights.SemiBold;
            DockPanel.SetDock(addNote, Dock.Right);
            DockPanel.SetDock(noteBack, Dock.Left);
            heading.Children.Add(addNote);
            heading.Children.Add(noteBack);
            heading.Children.Add(notesHeading);
            DockPanel.SetDock(heading, Dock.Top);
            notesPane.Children.Add(heading);

            notesStatus = ToolStatus();
            DockPanel.SetDock(notesStatus, Dock.Bottom);
            notesPane.Children.Add(notesStatus);
            var content = new Grid();
            notesList = new IslandListScrollViewer(DarkVerticalScrollbarStyle, () => settings.Animation, NotesRowHeight * 2) {
                Height = NotesRowHeight * NotesVisibleRows,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly, Content = notesRows };
            AutomationName(notesList, "Saved notes");
            notesListFrame = new Border { Child = notesList, Background = Brushes.Black, BorderBrush = NotesDivider,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 8, 11, 8),
                VerticalAlignment = VerticalAlignment.Top };
            content.Children.Add(notesListFrame);

            noteEditor = ToolInput("Note text. The first line is the title.");
            noteEditor.AcceptsReturn = true;
            noteEditor.TextWrapping = TextWrapping.Wrap;
            noteEditor.VerticalContentAlignment = VerticalAlignment.Top;
            noteEditor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            noteEditor.Background = Brushes.Black;
            noteEditor.BorderThickness = new Thickness(0);
            noteEditor.Padding = new Thickness(5, 7, 7, 7);
            noteEditor.TextChanged += delegate { UpdateOpenNote(); };
            notesEditorView = new DockPanel { Margin = new Thickness(11, 0, 11, 0) };
            var save = PillActionButton("Save", "Save note and return to list", NeutralButtonFill, White, SaveNoteAndReturn);
            save.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(save, Dock.Bottom);
            notesEditorView.Children.Add(save);
            notesEditorView.Children.Add(noteEditor);
            content.Children.Add(notesEditorView);
            notesPane.Children.Add(content);

            if (!testing)
            {
                try { notes.AddRange(NotesStore.Read(IslandData.FilePath("notes-library.txt"), IslandData.FilePath("notes.txt"))); }
                catch (InvalidDataException) { notesReadFailed = true; }
                catch (IOException) { notesReadFailed = true; }
                catch (UnauthorizedAccessException) { notesReadFailed = true; }
            }
            ShowNotesList();
            if (notesReadFailed)
            {
                addNote.IsEnabled = false;
                notesStatus.Text = "Could not read the saved notes.";
            }
            return notesPane;
        }

        static Button NotesIcon(string glyph, string name, Action action)
        {
            var button = ClipboardButton(glyph, name, action);
            button.Width = button.Height = 30;
            button.FontSize = 19;
            button.Padding = new Thickness(0);
            button.Margin = new Thickness(0, 2, 7, 2);
            button.VerticalAlignment = VerticalAlignment.Center;
            return button;
        }

        void ShowNotesList()
        {
            bool switchingViews = expanded && page == "Notes" && notesEditorView.Visibility == Visibility.Visible;
            if (switchingViews) PrepareIslandTransition();
            openNote = null;
            notesHeading.Text = "Notes";
            notesHeading.FontSize = 25;
            noteBack.Visibility = Visibility.Collapsed;
            notesEditorView.Visibility = Visibility.Collapsed;
            addNote.Visibility = notesListFrame.Visibility = Visibility.Visible;
            if (!notesDirty && !notesReadFailed) notesStatus.Text = "";
            RefreshNotesList();
            if (switchingViews) ResizeIsland(requestedWidth);
        }

        void OpenNote(IslandNote note)
        {
            bool switchingViews = expanded && page == "Notes" && notesEditorView.Visibility != Visibility.Visible;
            if (switchingViews) PrepareIslandTransition();
            SaveNotes();
            openNote = note;
            loadingNote = true;
            noteEditor.Text = note.Text;
            noteEditor.CaretIndex = noteEditor.Text.Length;
            loadingNote = false;
            notesHeading.Text = notes.Contains(note) ? "Edit note" : "New note";
            notesHeading.FontSize = 16;
            notesListFrame.Visibility = addNote.Visibility = Visibility.Collapsed;
            notesEditorView.Visibility = noteBack.Visibility = Visibility.Visible;
            if (!notesDirty) notesStatus.Text = notes.Contains(note) ? "" : "Use the first line for the title.";
            if (switchingViews) ResizeIsland(requestedWidth);
            if (!testing) Dispatcher.BeginInvoke(new Action(() => noteEditor.Focus()), DispatcherPriority.Input);
        }

        void UpdateOpenNote()
        {
            if (loadingNote || openNote == null) return;
            openNote.Text = noteEditor.Text;
            bool existing = notes.Contains(openNote);
            if (!existing && openNote.Text.Length == 0) return;
            if (!existing) notes.Add(openNote);
            openNote.ModifiedUtc = DateTime.UtcNow;
            notesDirty = true;
            saveNotesAt = DateTime.UtcNow.AddMilliseconds(500);
            notesStatus.Text = "Saving…";
        }

        void RefreshNotesList()
        {
            notesRows.Children.Clear();
            if (notes.Count == 0 && !notesReadFailed)
                notesRows.Children.Add(new TextBlock { Text = "Use + to add a note.", Foreground = NotesQuiet, Margin = new Thickness(6, 9, 6, 0) });
            foreach (var note in notes.OrderByDescending(item => item.ModifiedUtc))
            {
                string title, preview;
                note.GetPreview(out title, out preview);
                var titleText = Label(title, 14, White);
                titleText.FontWeight = FontWeights.SemiBold;
                titleText.TextTrimming = TextTrimming.CharacterEllipsis;
                var detail = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
                var date = Label(NoteDate(note.ModifiedUtc), 11, NotesQuiet);
                date.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(date, Dock.Left);
                detail.Children.Add(date);
                var previewText = Label(preview, 11, NotesQuiet);
                previewText.TextTrimming = TextTrimming.CharacterEllipsis;
                detail.Children.Add(previewText);
                var entry = new StackPanel();
                entry.Children.Add(titleText);
                entry.Children.Add(detail);
                var row = ActionButton("", "Open note " + title, () => OpenNote(note));
                row.Content = entry;
                row.Template = NotesRowSkin;
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Padding = new Thickness(7, 6, 7, 6);
                row.Margin = new Thickness(0);

                var delete = ActionButton("", "Delete note " + title, () => DeleteNote(note, title));
                delete.Content = ActivityIcon(NotesTrashIcon, NotesDeleteInk, false, 17);
                delete.Template = NotesRowSkin;
                delete.Width = 34;
                delete.Padding = new Thickness(0);
                delete.Margin = new Thickness(0);
                delete.IsEnabled = !notesReadFailed;
                DockPanel.SetDock(delete, Dock.Right);
                var rowActions = new DockPanel();
                rowActions.Children.Add(delete);
                rowActions.Children.Add(row);
                notesRows.Children.Add(new Border { Child = rowActions, Height = NotesRowHeight,
                    BorderBrush = NotesDivider, BorderThickness = new Thickness(0, 0, 0, 1) });
            }
        }

        void DeleteNote(IslandNote note, string title)
        {
            int index = notes.IndexOf(note);
            if (notesReadFailed || index < 0) return;
            if (!testing)
            {
                notesDeletePromptOpen = true;
                try
                {
                    if (MessageBox.Show(this, "Delete “" + title + "”?", "Delete note", MessageBoxButton.YesNo,
                        MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                }
                finally { notesDeletePromptOpen = false; }
            }

            bool hadUnsavedChanges = notesDirty;
            notes.RemoveAt(index);
            notesDirty = true;
            if (!SaveNotes())
            {
                notes.Insert(index, note);
                notesDirty = hadUnsavedChanges;
                notesStatus.Text = "Could not delete the note.";
                return;
            }
            RefreshNotesList();
        }

        static string NoteDate(DateTime utc)
        {
            var local = utc.ToLocalTime();
            int days = (DateTime.Today - local.Date).Days;
            if (days == 0) return local.ToString("t");
            if (days == 1) return "Yesterday";
            if (days > 1 && days < 7) return local.ToString("dddd");
            return local.ToString("d");
        }

        static ControlTemplate BuildNotesRowSkin()
        {
            const string markup = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Row"" Background=""Black"" Padding=""{TemplateBinding Padding}"">
    <ContentPresenter HorizontalAlignment=""Stretch"" VerticalAlignment=""Center"" />
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Row"" Property=""Background"" Value=""#121214"" /></Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True""><Setter TargetName=""Row"" Property=""Background"" Value=""#17171A"" /></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
        }

        static Style BuildDarkVerticalScrollbarStyle()
        {
            const string markup = @"
<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
       xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""ScrollBar"">
  <Setter Property=""Width"" Value=""9"" />
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""ScrollBar"">
        <Border Background=""Black"">
        <Track x:Name=""PART_Track"" Orientation=""Vertical"" IsDirectionReversed=""True"">
          <Track.Resources>
            <Style TargetType=""RepeatButton"">
              <Setter Property=""Focusable"" Value=""False"" />
              <Setter Property=""Template"">
                <Setter.Value>
                  <ControlTemplate TargetType=""RepeatButton""><Border Background=""Transparent"" /></ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
          </Track.Resources>
          <Track.DecreaseRepeatButton><RepeatButton Command=""ScrollBar.PageUpCommand"" /></Track.DecreaseRepeatButton>
          <Track.Thumb>
            <Thumb MinHeight=""20"">
              <Thumb.Template>
                <ControlTemplate TargetType=""Thumb"">
                  <Grid Background=""Transparent"">
                    <Border x:Name=""Indicator"" Background=""#47474E"" Width=""3"" Margin=""0,0,1,0""
                            HorizontalAlignment=""Right"" CornerRadius=""1.5"" />
                  </Grid>
                </ControlTemplate>
              </Thumb.Template>
            </Thumb>
          </Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton Command=""ScrollBar.PageDownCommand"" /></Track.IncreaseRepeatButton>
        </Track>
        </Border>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(markup);
        }

        void SaveNoteAndReturn()
        {
            if (SaveNotes()) ShowNotesList();
        }

        bool SaveNotes()
        {
            if (notesReadFailed) return false;
            if (!notesDirty) return true;
            try
            {
                if (!testing) NotesStore.Write(IslandData.FilePath("notes-library.txt"), notes);
                notesDirty = false;
                notesStatus.Text = openNote == null ? "" : "Saved locally.";
                return true;
            }
            catch (IOException) { NotesSaveFailed(); }
            catch (UnauthorizedAccessException) { NotesSaveFailed(); }
            return false;
        }

        void NotesSaveFailed()
        {
            saveNotesAt = DateTime.UtcNow.AddSeconds(8);
            notesStatus.Text = "Could not save notes. Your changes are still open.";
        }

        void SeedNotesPreview()
        {
            notes.Add(new IslandNote { Text = "Grocery list\nOat milk, lemons, rice", ModifiedUtc = DateTime.UtcNow });
            notes.Add(new IslandNote { Text = "Weekend plans\nPick up the library books", ModifiedUtc = DateTime.UtcNow.AddDays(-1) });
            notes.Add(new IslandNote { Text = "Project checklist\nReview the draft after the call", ModifiedUtc = DateTime.UtcNow.AddDays(-2) });
            notes.Add(new IslandNote { Text = "Meeting notes\nSend the revised schedule", ModifiedUtc = DateTime.UtcNow.AddDays(-4) });
            notes.Add(new IslandNote { Text = "Books to read", ModifiedUtc = DateTime.UtcNow.AddDays(-8) });
            ShowNotesList();
        }
    }
}
