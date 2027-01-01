# CouchCast

Play movies from your Windows laptop on your Android TV, and control them from the couch. No HDMI cable.

The laptop sends the movie file to the TV over your own Wi-Fi and the TV plays it, so you get the original quality whenever the TV supports the format. You can also mirror the whole laptop screen, with sound. No accounts, no cloud servers.

![The CouchCast window](docs/laptop.png)

## Download

Get both files from the [latest release](https://github.com/retro0o0o/CouchCast/releases/latest):

| File | What it is |
|---|---|
| `CouchCast.exe` | Laptop app for Windows 10/11 (about 700 KB) |
| `CouchCast-TV.apk` | TV app for Android TV / Google TV (about 65 KB, Android 8.0 or newer) |

The laptop also needs two free programs:

- [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)
- [FFmpeg](https://ffmpeg.org/download.html). The easiest way is `winget install Gyan.FFmpeg`. Or put `ffmpeg.exe` and `ffprobe.exe` next to `CouchCast.exe`.

## Setup (one time)

1. **TV:** install `CouchCast-TV.apk`, for example from a USB stick with a file manager app, or with `adb install CouchCast-TV.apk`. Then open CouchCast.
2. **Laptop:** run `CouchCast.exe`. It finds the TV by itself when both are on the same Wi-Fi.
3. **Pair:** press **Connect**. If both screens show the same number, choose **Yes, connect** with the TV remote.

After that, the laptop connects by itself whenever CouchCast is open on both.

## Using it

- **Play a movie:** choose a file or drop it on the window. MKV, MP4, AVI and most other formats work. H.264 and HEVC are sent untouched if the TV can play them; anything else is converted while it plays.
- **Keys on the laptop:** Space pauses, Left / Right skip 10 seconds, Up / Down change the TV volume.
- **TV remote:** OK pauses, Left / Right skip, Back stops.
- **Sound tracks and subtitles:** switch between them while the movie plays. Text subtitles inside the movie work, and so do `.srt` files. One with the same name next to the movie is listed by itself; for any other, press **Subtitles**, then **Choose a subtitle file...**, or drop it on the window while the movie plays.
- **Continue watching:** CouchCast remembers where you stopped.
- **Show laptop screen:** mirrors everything, with sound. The laptop can mute itself meanwhile.
- If the Wi-Fi drops for a moment, it reconnects and carries on from the same place.

## How big is the delay?

- **Movies:** it doesn't matter, because the TV plays the file itself with picture and sound in step. A skip took 1 to 2 seconds in testing.
- **Mirroring:** about 0.2 seconds on the one TV it was measured on (a TCL with Android 11, over 2.4 GHz Wi-Fi). The figure comes from timestamps and leaves out the panel's own delay. Good for videos, too slow for fast games.

## Security

- **Nothing goes through the internet.** The laptop talks straight to the TV.
- **Everything after connecting is encrypted** with AES-256-GCM.
- **Pairing is protected against interception.** The devices do a key exchange (ECDH P-256), and the number on both screens only matches if nobody is in the middle.
- **Only approved laptops can connect.** The laptop's copy of the key is encrypted with Windows (DPAPI). The TV's copy is in the app's private storage.
- The TV only listens while CouchCast is open on its screen.

## Limitations

- Netflix, Prime Video and similar services usually show a black picture when mirrored, because of their copy protection.
- Picture subtitles (from Blu-ray or DVD) aren't supported.
- HDR movies and surround sound: sound is always sent as stereo, and HDR hasn't been tested.
- Mirroring shows the main display only.
- So far it has been tested on one laptop with Intel graphics and one TV, using short clips.

## Building from source

- **Laptop** (needs the .NET 9 SDK):
  `cd pc; dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ..\out`
- **TV** (needs a JDK and the Android SDK with `platforms;android-34` and `build-tools;34.0.0`; set `ANDROID_HOME` to the SDK folder):
  `tv\build_apk.ps1`
  The first build creates a signing key in `tv\keystore\`. Keep it private and keep it safe: app updates must be signed with the same key.
- **Tests:** `tests` contains a pretend TV that checks everything the laptop sends. It needs a few short sample videos in the folder you pass to it.

## License

[MIT](LICENSE). Uses [NAudio](THIRD-PARTY.md).
