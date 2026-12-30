# MyDock Dynamic Island

Copy the entire **MyDockFinder 2024** folder to another Windows PC and run **Dock_64.exe** there. The launcher starts MyDockFinder from **Dock_64.original.exe** and starts Dynamic Island in the background from the same folder. The Island appears while MyDockFinder is running. The optional Windows sign-in task applies only to the PC where it was enabled.

The pitch-black island stays above regular desktop windows at the top center of the selected display. It hides automatically while a video or game is full screen on that display and returns when you leave full screen.

- Hover over the island to preview any media session Windows still detects, including paused media. Click the top of the player to pin it. When playback pauses, the compact pill keeps its artwork and shows four steady dots. Double-click the top to return to the plain idle pill for that paused track. The artwork and moving bars return when playback resumes. Click outside or press **Esc** to dismiss the pinned view.
- The player shows artwork and timeline information supplied by the active Windows media app. The visualizer analyzes the default Windows output mix while playback is active, using six frequency ranges in the compact and expanded players and fifteen in the lyrics panel. Its colors come from the artwork. It does not save audio. The played track, scrubber, and timestamps are white.
- The microphone opens a wider lyrics panel with an artwork-colored backdrop and rounded visualizer bars. The panel includes a seek bar with timestamps, previous/play-pause/next buttons, and Windows output volume and mute. The Island looks up new tracks through LRCLIB without a key, including browser playback when Windows reports enough information to identify the track. A local LRC or text file and an optional Musixmatch key are available when LRCLIB has no match. Timed lyrics follow playback and seeking. After you scroll manually, the view returns to the current line three seconds after your last scroll.
- The **Timer** tab has separate hours, minutes, and seconds wheels. Scroll, drag, or use the arrow keys to set the duration, then click **Start**. A running timer has its own orange ring beside the music pill. Hover for pause and cancel, or click its countdown to open the segmented progress view.
- New Bluetooth connections show a three-second banner. Earbuds use an earbuds pictogram. The battery reading is shown when Windows supplies it for that device.
- Changes to Windows brightness and output volume show a two-second level bar. Playing media and running timers keep their own bubbles beside it, and the previous Island view returns when the level bar closes. Brightness alerts use the display levels reported by Windows.
- Right-click the island for **Timer**, **Clock (Alarms)**, **Clipboard**, **Notes**, and **Music**, in that order. The Music tab shows playback controls above your three latest songs and keeps their listening positions locally. **Play** tries the existing source player first and opens the saved song link when needed. **Ctrl+Alt+Space** opens app search.
- Clipboard shows the five most recent copied images or text items as square cards in one row. Click a card to copy it, use **Clear history** to clear the island’s list, or use **Expand** to open Windows Clipboard History (**Win+V**). Screenshots larger than 2560 pixels on either side are scaled in the island’s history. The island starts collecting when it is running and does not import Windows clipboard history.
- **Notes** shows an autosaving local list. Click **+** to write a note or select a list entry to edit it. The first line becomes its title. **Save** saves the note and returns to the list.
- In **Alarms**, add or edit an alarm with the hour, minute, and AM/PM wheels. Choose weekdays to repeat or leave them clear for a one-time alarm.
- A finished timer plays the supplied guitar alert three times, with two seconds of silence between plays. Alarms loop that alert for up to five minutes. **×**, timer restart, or cancel stops the sound immediately. The timer’s repeat arrow restarts the same duration. In full screen the alert sounds and the pill waits until the island is visible. Alarms do not wake a sleeping PC.
- **Search** launches installed apps. **Windows Search** opens the system search for files and settings.
- **Settings** controls media, power and volume alerts, animation, the monitor and vertical offset, the keyboard shortcut, and whether the background helper starts at Windows sign-in.
- The Windows tray icon opens the settings, shows or hides the island, or exits it.

The app is a Windows companion with its own settings panel. Siri, AirDrop, iPhone Live Activities, and third-party macOS activity integrations are outside its scope. The Notifications button opens Windows Notification Center.

The island has no pinned or running-app icon in this installation’s Dock. Its controls are available from the island itself and its notification-area menu.

This copy's MyFinder styling sets the background opacity, blur, and wallpaper tint to zero. The regular MyFinder icons and Control Center controls still use MyDockFinder's own settings.

To rebuild from source, run `Build.ps1` from PowerShell. The build uses the Windows .NET Framework compiler and needs no package downloads.
