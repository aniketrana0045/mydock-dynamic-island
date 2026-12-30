## Installation
<img width="2557" height="1599" alt="image" src="https://github.com/user-attachments/assets/edfc476d-19b3-4275-a979-7eac2114b29f" />
FIRST MAKE SURE THAT SMART APP CONTROL IN WINDOW SECURITY IS TURNED OFF , SO IT WILL NOT INTERFARE WITH DYNAMIC ISLAND

1. Download or clone this repository.
2. Extract the complete project folder if downloaded as a ZIP.
3. Open the folder containing `Dock_64.exe`.
4. Run `Dock_64.exe`.
5. <img width="2559" height="1593" alt="image" src="https://github.com/user-attachments/assets/bcf92207-4c8e-47a7-8cbe-1ccd8490f4a2" />
6. after this right click icon tray empty space and select preference
7. <img width="2559" height="1595" alt="image" src="https://github.com/user-attachments/assets/2f656c1c-ca71-4896-82a9-a416a401936f" />
8.to automatic start on boot
9. <img width="2559" height="1595" alt="image" src="https://github.com/user-attachments/assets/7179c9c2-d339-461d-a217-1bc3239855b7" />
10.to edit top left logo
   <img width="2559" height="1599" alt="image" src="https://github.com/user-attachments/assets/f3505459-605c-4176-95d9-88fdfbfad7b1" />
 there you can select any png file you want to display at top left

# MyDockFinder & Dynamic Island for Windows

![Platform](https://img.shields.io/badge/Platform-Windows-0078D6?logo=windows)
![Language](https://img.shields.io/badge/Language-C%23-512BD4)
![Framework](https://img.shields.io/badge/Framework-.NET-512BD4)
![Status](https://img.shields.io/badge/Status-Active-success)

A macOS and iOS-inspired Windows desktop customization project that integrates MyDockFinder with a functional Dynamic Island, bringing a modern and interactive desktop experience to Windows.

## Features

### Dynamic Island
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/9c04dd2f-a58f-4c9a-9bc6-4eb2488f01fb" />


- Pitch-black interface with smooth animations.
- Compact and expanded interactive layouts.
- Automatic hiding during fullscreen gaming and video playback.
- Customizable monitor selection and screen position.

### Music & Media


<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/23e900ee-964e-45a3-a740-b2702d8dc464" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/b68f5f74-5f36-46d2-9aa1-f3b266febd8c" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/c5572d19-7af8-46c7-a835-a2ac15c5191c" />


- Real-time music playback controls.
- Album artwork and adaptive visualizer colors.
- Audio spectrum visualization.
- Synchronized lyrics through LRCLIB.
- Playback seeking and volume controls.
- Support for Windows-compatible media sessions.

### Productivity
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/a73af3b7-9c73-433f-ae5d-3a3d543a19b2" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/ce55cad3-90dd-42b0-bd03-bd4eda9b1f74" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/6ced4546-e19f-4f52-885b-113a31c247bb" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/89279127-7f11-4a3e-b000-722dd6533945" />
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/2c7e3d69-2760-40c7-8cf0-72ef7a980cba" />

- Countdown timer with interactive progress indicators.
- Custom alarms with recurring weekday support.
- Clipboard history with text and image previews.
- Autosaving notes.
- Quick application search using `Ctrl + Alt + Space`.

### Charging Animation ⚡
<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/e8b447df-c940-4890-a2ab-6a0f78ae227e" />


### Integrated Search Box with Everything

<img width="2560" height="1600" alt="image" src="https://github.com/user-attachments/assets/e834530e-855a-45dd-adec-09df2b8efc86" />
Make sure you have installed and running everything in your pc to use that feature

Everything installation Link - https://www.voidtools.com/downloads/

### System Integration
<img width="2558" height="1599" alt="image" src="https://github.com/user-attachments/assets/fba9a893-fd73-407b-a452-fcf1eced011d" />
<img width="2559" height="1599" alt="image" src="https://github.com/user-attachments/assets/25310dc7-3c5c-42f6-9f4c-401fa04db58f" />
<img width="2559" height="1599" alt="image" src="https://github.com/user-attachments/assets/0c995ed7-08f6-437e-983e-22c528f794f8" />

- Bluetooth connection notifications.
- Bluetooth device battery indicators when available.
- Brightness and volume indicators.
- Windows Notification Center integration.
- Optional automatic startup at Windows sign-in.

### MyDockFinder Integration

- macOS-inspired desktop dock.
- Customizable icons and themes.
- Transparent MyFinder styling.
- Integrated launcher for both MyDockFinder and Dynamic Island.
- Portable folder-based architecture.




The integrated launcher is designed to start both MyDockFinder and Dynamic Island automatically.

**Important:** Keep all project files and folders together. Moving only the executable may prevent the integration from working correctly.

## Keyboard Shortcuts

| Shortcut | Function |
|---|---|
| Ctrl + Alt + Space | Quick application search |
| Esc | Dismiss expanded media view |
| Win + V | Windows clipboard history |
| Right-click Island | Open Dynamic Island tools |

## Technologies Used

- C#
- .NET Framework
- Windows API
- PowerShell
- Windows Media Session Integration
- Windows Audio Integration
- LRCLIB API

## Project Structure

```text
MyDockFinder & Dynamic Island/
├── Dock_64.exe
├── Dock_64.original.exe
├── Dynamic Island/
│   ├── Dynamic Island.exe
│   ├── Island.cs
│   ├── IslandActivities.cs
│   ├── IslandNotes.cs
│   ├── IslandLyrics.cs
│   ├── IslandAlarms.cs
│   ├── AudioSpectrum.cs
│   ├── BluetoothDevices.cs
│   ├── WindowsIntegration.cs
│   ├── PortableDockLauncher.cs
│   └── Build.ps1
├── themes/
├── lang/
└── config.ini
```


The build uses the Windows .NET Framework compiler without requiring additional package downloads.

## Privacy

- Audio visualization is processed locally without recording audio.
- Notes are saved locally.
- Lyrics retrieval requires an internet connection.
- Clipboard history is collected while Dynamic Island is running.

## Developer

**Aniket Rana**

Computer Science and Engineering — Artificial Intelligence & Machine Learning.

## Credits & Disclaimer

This project is an independent Windows customization and integration project inspired by Apple's macOS and iOS interfaces.

MyDockFinder belongs to its respective developers. All third-party software, assets and trademarks belong to their respective owners and remain subject to their original licensing terms.

This project is not affiliated with Apple Inc.

## Support

If you like this project, consider giving the repository a star.

Suggestions, feature requests and bug reports are welcome through GitHub Issues.

---

**Bringing the Dynamic Island experience to Windows.**
