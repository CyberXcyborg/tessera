<h1><img src="docs/banner.png" alt="Tessera: notes, tasks and databases in one place"></h1>

Notes, tasks and databases in one place. Tessera is a free, native program for Windows, macOS, Linux and Android. It works without internet and without an account. If you want to use it on several devices or with other people, you run your own small server: no cloud, no subscription.

**Website:** [cyberxcyborg.github.io/tessera](https://cyberxcyborg.github.io/tessera/)

![A board with projects](docs/database.png)

- **Pages** inside pages, with cover, symbol, comments, earlier versions and trash
- **Blocks**: text, headings, lists, to-dos, toggles, quotes, callouts, code, tables, columns, images, files, bookmarks, table of contents
- **Databases** as table, board, list, gallery, calendar, timeline or chart, with filters, sorting, relations, rollups and formulas
- **Together**: changes of others appear while you look at the page; everything also works offline and is sent later
- Tabs, search across everything, links between pages, templates, dark colours
- Import of Markdown, text, CSV and ZIP files (also an export from Notion); export as Markdown, CSV or HTML

<p><img src="docs/page.png" height="380" alt="A page on the computer"> <img src="docs/phone.png" height="380" alt="The same page on a phone"></p>

**Contents:** [Install the app](#install-the-app) · [Install the server](#install-the-server) · [Over the internet](#over-the-internet) · [Backup](#backup) · [Update and remove](#update-and-remove) · [Problems](#problems) · [Security](#security) · [Build it yourself](#build-it-yourself) · [Support](#support)

## Install the app

Download the file for your system from the [latest release](https://github.com/CyberXcyborg/tessera/releases/latest).

| System | File | What to do |
| --- | --- | --- |
| Windows 10/11 | `Tessera-…-windows-x64.zip` | Unpack it and start `Tessera.exe`. The first time, choose *More info → Run anyway*. |
| Mac with M chip, macOS 12+ | `Tessera-…-mac-apple-silicon.dmg` | Open it and drag Tessera into Applications. Allow the first start in *System Settings → Privacy & Security → Open Anyway*. |
| Mac with Intel | `Tessera-…-mac-intel.dmg` | The same. |
| Ubuntu, Debian | `tessera_…_amd64.deb` | `sudo apt install ./tessera_1.0.0_amd64.deb` |
| Other Linux | `Tessera-…-linux-amd64.tar.gz` | Unpack it and start `tessera/Tessera`. |
| Android 8+ | `Tessera-…-android.apk` | Open it on the phone and allow the installation. |

Windows and macOS show a warning because the programs are not signed with a paid certificate.

For computers with an ARM processor there are `arm64` files for Windows and Linux. The Windows one has not been tested yet.

**That is all if you use Tessera on one device.** The server is only for several devices or several people.

## Install the server

You need a computer that is always on, with Debian 12+ or Ubuntu 22.04+: a small rented server, an old PC or a Raspberry Pi with a 64-bit system. Other Linux systems: see [below](#other-linux-systems).

### 1. Install

Find out the processor with `dpkg --print-architecture`. It prints `amd64` or `arm64`; for `arm64`, use that word in both file names.

```sh
wget https://github.com/CyberXcyborg/tessera/releases/latest/download/tessera-server_1.0.0_amd64.deb
sudo apt install ./tessera-server_1.0.0_amd64.deb
```

The server runs now, and starts by itself whenever the computer starts.

### 2. Get the setup code

```sh
sudo journalctl -u tessera-server | grep "setup code" | tail -1
```

Nothing there? The very first start takes a few seconds; try again. Only somebody with this code can create the first account. The code changes when the server restarts, and is gone after the first account.

### 3. Find the address of the server

```sh
hostname -I
```

The first number is the address, for example `192.168.1.20`. In Tessera you enter it with the port: `192.168.1.20:7420`.

If the server has a firewall, open the port: `sudo ufw allow 7420/tcp`.

### 4. Create the first account

In the app on your computer or phone:

1. Open *Settings → Team → Share this workspace…*
2. Enter the server address and choose *I have a code*.
3. Enter the setup code, your name, email and a password with at least 10 characters. The server sends no emails; the address is only your sign-in name.
4. Choose *Create account*, then *Share this workspace*.

### 5. Add your other devices

On the other device, open the menu at the workspace name at the top left, choose *Connect to a server…*, sign in with the same email and password, and choose the workspace.

### 6. Invite other people

Open *Settings → Team*, choose whether the person can edit or only view, and choose *Create invitation*. Send the text to the person. They open *Connect to a server…* in their app, enter the server address, choose *I have a code* and enter the code from the invitation. A code works once and for seven days.

### Settings

They are in `/etc/default/tessera-server`. After a change: `sudo systemctl restart tessera-server`.

| Setting | Meaning |
| --- | --- |
| `TESSERA_URL` | Address and port to listen on. Normal: `http://0.0.0.0:7420` |
| `TESSERA_CERT`, `TESSERA_KEY` | Certificate and key as PEM files, for `https://` without a web server in front |
| `TESSERA_MAX_FILE_MB` | Largest attachment in megabytes. Normal: 100 |

The data is in `/var/lib/tessera-server`.

### Other Linux systems

For every system with systemd:

```sh
wget https://github.com/CyberXcyborg/tessera/releases/latest/download/tessera-server-1.0.0-linux-amd64.tar.gz
sudo tar -xzf tessera-server-1.0.0-linux-amd64.tar.gz -C /opt --no-same-owner
sudo cp /opt/tessera-server/tessera-server.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now tessera-server
```

Continue with step 2. The settings file does not exist yet; create `/etc/default/tessera-server` when you need it. Where this guide says `sudo tessera-server …`, write `sudo TESSERA_DATA=/var/lib/tessera-server /opt/tessera-server/tessera-server …`.

## Over the internet

Tessera accepts unencrypted `http://` addresses only in your own network and in Tailscale. There are two ways to reach the server from outside.

### With Tailscale (easiest, no domain needed)

Install [Tailscale](https://tailscale.com/download) on the server and on every device, and sign in. `tailscale ip -4` on the server prints its address, for example `100.101.102.103`. In Tessera enter `100.101.102.103:7420`. Tailscale encrypts the connection.

### With your own domain

You need a domain whose DNS entry points to the server, and the ports 80 and 443 have to be reachable from the internet. [Caddy](https://caddyserver.com) gets the certificate by itself:

```sh
sudo apt install caddy
```

Replace the content of `/etc/caddy/Caddyfile`, with your own domain:

```
notes.example.org {
    reverse_proxy 127.0.0.1:7420
}
```

In `/etc/default/tessera-server`, set this, so that nobody gets past Caddy:

```
TESSERA_URL=http://127.0.0.1:7420
```

```sh
sudo systemctl restart tessera-server
sudo systemctl reload caddy
```

In Tessera enter `notes.example.org`.

## Backup

```sh
sudo tessera-server backup /root/tessera.db     # works while the server is running
sudo cp -rT /var/lib/tessera-server/files /root/tessera-files
```

The second command copies the attachments. It fails when nobody has added a picture or file yet; that is fine. Keep both on another computer.

To restore, also on a new computer where the server was installed and started once:

```sh
sudo systemctl stop tessera-server
sudo sh -c 'cd /var/lib/tessera-server/ &&
  rm -rf server.db server.db-wal server.db-shm files &&
  cp /root/tessera.db server.db &&
  cp -r /root/tessera-files files &&
  chown -R --reference=. server.db files'
sudo systemctl start tessera-server
```

Newer notes that are still on somebody's computer or phone are sent to the server again.

## Update and remove

**Update:** make a backup, download the new file and install it the same way as the first time. The data stays. This is also true for the apps.

**Remove the server:** `sudo apt remove tessera-server`. The notes stay on the server. To delete them too, forever:

```sh
sudo rm -rf /var/lib/tessera-server /var/lib/private/tessera-server
```

## Problems

| Problem | What to do |
| --- | --- |
| *The server cannot be reached* | On the server: `systemctl status tessera-server` must say `active (running)`, and `curl http://127.0.0.1:7420/api/hello` must answer. Then it is the firewall or the address. |
| *The certificate is not trusted* | The certificate is self-made, expired or for another name. Use a real domain with Caddy, or Tailscale. |
| *This address is not encrypted* | An `http://` address outside your own network. Use one of the two ways in [Over the internet](#over-the-internet). |
| *This code is not valid* | Setup codes change at every restart of the server: look again (step 2). Invitations work once and for seven days. |
| Forgotten password | On the server: `sudo tessera-server reset-password EMAIL`. It also signs the account out everywhere. |
| What does the server say? | `sudo journalctl -u tessera-server -n 50` |

Found a mistake? Please open an [issue](https://github.com/CyberXcyborg/tessera/issues).

## Security

- The apps encrypt the sign-in to the server with a key that the system protects: Keychain on macOS, DPAPI on Windows, the keyring on Linux, Keystore on Android. A Linux system without a keyring does not save it and asks again at every start.
- The server keeps only hashes of passwords and sign-ins.
- The notes themselves are not encrypted on the disk, neither in the apps nor on the server. Use the encryption of the system for that: FileVault, BitLocker or LUKS. Phones have it already. Whoever manages the server can read the notes on it.

## Build it yourself

You need a Mac or Linux with `git`, `curl` and Python 3. The first start downloads the .NET SDK into the folder `.tools`; nothing is installed on your system.

```sh
git clone https://github.com/CyberXcyborg/tessera.git
cd tessera
./test.sh                  # all tests
./package.sh linux server  # only some packages: mac windows linux android server
./package.sh               # all packages, into dist/
```

- The Mac packages need a Mac.
- Android needs [Android Studio](https://developer.android.com/studio) and, once, `bash -c 'source ./env.sh && dotnet workload install android'`.
- The first Android build makes a signing key, `packaging/android.keystore` and `packaging/android.password`. **Keep both and never publish them.** Android installs an update only when it is signed with the same key. Your own build therefore cannot update the app from the releases here: uninstall that one first, and export notes that are only on the phone.

| Folder | Content |
| --- | --- |
| `src/Tessera` | the program: `Model`, `Storage` (SQLite), `Editor`, `Database`, `Sync`, `UI` |
| `src/Tessera.Android` | the start for Android; uses the same source code |
| `src/Tessera.Server` | the server |
| `tests` | tests, including ones that use the real windows |
| `packaging` | makes the packages |
| `tools/logo.cs` | draws the logo in all sizes |

## Support

Tessera is free. If it helps you, you can buy me a coffee:

<a href="https://buymeacoffee.com/cyberxcyborg"><img src="https://cdn.buymeacoffee.com/buttons/v2/default-yellow.png" height="50" alt="Buy Me a Coffee"></a>

## Licence

[MIT](LICENSE): use, change and share it as you like, also commercially, as long as the licence text stays with it. Parts made by others are listed in [THIRD-PARTY.md](THIRD-PARTY.md).

Tessera is an independent project and has no connection to Notion Labs, Inc.
