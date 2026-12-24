# PlayFaolan.exe - the player launcher

`Faolan.Play` builds `PlayFaolan.exe`, the one file a server operator hands to players. A player drops it into their
Steam Age of Conan folder and double-clicks it. The game starts against the Faolan server. The install is not edited,
so starting the game from Steam still plays retail. `Faolan.ClientLauncher` is the developer tool; this is its
player-facing sibling, with no options to learn and nothing to restore.

The download is only our own code: a native exe of about 3 MB, with no .NET runtime to install, no game file, no
patched copy of one and no Funcom artwork (the icon is `logo.ico`).

## How it works

The client loads `SelfConfig.xml`, `UniversalConfig.xml` and `LocalConfig.xml`, in that order, each through its
resource search path, and the last file loaded wins a key. The search path's first entry is the current directory;
the data root (`Data\`) and the sound and setup roots follow (`ResolveDataDirectories`, client `0xc34a20`;
`ReloadConfigObject`, client `0xa7cf90`). The login server is `LocalConfig.xml`'s `<UniverseAddr>`. So a second
`LocalConfig.xml` beside the install's cannot override it, but a client whose current directory holds a different
one reads that one.

`PlayFaolan.exe` therefore keeps a folder, `<game>\PlayFaolan\`, that mirrors the install and differs from it in one
file (`ShadowInstall`):

- every directory of the install is a **junction** there and every file a **hard link**. Neither needs
  administrator rights or developer mode (a symbolic link would), neither costs disk space, and both need the folder
  on the install's NTFS volume, which is why it sits inside the install;
- its `LocalConfig.xml` is a copy of the install's with only `<UniverseAddr>` replaced, regenerated at every launch,
  so a Steam update to the other keys carries over;
- the mirror is refreshed at every launch. A Steam update replaces a file rather than rewriting it, which leaves the
  old link behind; the refresh notices (the two names no longer share a file index, and the install's copy is
  newer) and relinks it. A junction whose directory left the install is removed;
- the client is started from the mirror, with the mirror as its working directory, and with the two flags that let it
  run without the patcher: `-clienthash` (MD5 of the exe) and `-key` (a fresh `ClientLaunchToken`), as
  [client-launcher.md](client-launcher.md) describes. Arguments given to `PlayFaolan.exe` are passed on.

Run from a folder holding only `LocalConfig.xml`, the client starts but finds none of its interface text (the login
buttons are blank), which is why the whole install is mirrored rather than just the data root.

What the client writes into a linked file (preferences in the linked folders) lands in the install and is shared
with retail play. A file it creates or replaces lands in the mirror instead: it rewrites `AgeOfConan.log` and
`shader.cache.local` that way. The refresh keeps such a file while it is newer than the install's copy, so the client's
own shader cache survives, and relinks it once a Steam update makes the install's copy newer.
`PlayFaolan\PlayFaolan.log` records the last launch.

Removing it: delete `PlayFaolan.exe` and the `PlayFaolan` folder. Deleting a junction or a hard link deletes only the
link, but a tool that follows links while deleting a tree would empty the install: delete the folder from Explorer,
which removes a junction without entering it.

## Building it for your server

The server address is built into the exe, so players need nothing else. It is `Server:PublicAddress` and
`Server:UniverseAgentPort` of the server's `faolan.json`, and it must be reachable from the players' machines along
with the realm's ports (see the README's Configuration section).

```powershell
dotnet publish Faolan.Play -c Release -r win-x64 -p:PlayFaolanServer=play.example.org:7010 -o publish
```

The publish is a NativeAOT build, which needs the Visual Studio C++ build tools (the "Desktop development with C++"
workload) and `vswhere.exe` on `PATH` (it lives in `C:\Program Files (x86)\Microsoft Visual Studio\Installer`). Ship
`publish\PlayFaolan.exe`; the `.pdb` beside it is for debugging and stays home.

A `PlayFaolan.json` beside the exe overrides the built-in settings, for one build shared by several servers or a
player who wants the DX10 client:

```json
{ "Server": "play.example.org:7010", "DirectX10": true }
```

## Passwords

A client sends its password encrypted to the login server's DH public key, which the exe embeds
([01-crypto.md](../protocol/01-crypto.md)). Retail's client carries Funcom's key, which a Faolan server cannot decrypt,
so a server without `Server:PrivateKey` accepts every login on its account name alone: anyone who types another
player's account name is in. A public server needs the key:

1. `dotnet run --project Faolan -- --generate-login-key` prints a keypair. The private half goes into the server's
   `Server:PrivateKey` (in `faolan.user.json`, never committed); restart the server.
2. Build the exe with the public half:

   ```powershell
   dotnet publish Faolan.Play -c Release -r win-x64 -p:PlayFaolanServer=play.example.org:7010 -p:PlayFaolanLoginKey=<public key> -o publish
   ```

With a key, the exe being launched is the one file of the mirror that is a copy rather than a link: the copy carries
the server's public key in its key slot (`ClientLoginKeySlot`, the same edit `Faolan.ClientLauncher --patch-login`
makes), while the install's exe keeps Funcom's, so retail play is unaffected. The copy costs about 30 MB; it is
remade after a Steam update, and replaced by a link again in a build without a key. `"LoginKey"` in
`PlayFaolan.json` sets or replaces the key, so a rotated key needs no new build.

Once the server holds a key it refuses every client without the matching one: the operator's own development clients
need `Faolan.ClientLauncher --patch-login`, and players need the exe built with the new public key.

A failed login counts towards the throttle (5 per account name in 15 minutes, `LoginThrottle`) whether the password
was wrong or the account did not exist yet, so a player who tries to log in before registering can find the right
password refused for a while. The throttle is in memory, and a server restart clears it.

## Limits

- Windows only. A Linux player running the game under Proton would need the mirror built with the Wine prefix's
  tools; use `Faolan.ClientLauncher` there.
- The CDN keys stay retail's unless the build names the server's mirror (`-p:PlayFaolanCdn=http://play.example.org:7081`, or `"Cdn"` in `PlayFaolan.json`): the client then fetches its streamed content from that mirror, at the mirror's `Cdn:PublicAddress`.
