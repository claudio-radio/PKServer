# PKServer

**See, organize, edit and move the Pokémon in your save files, from any browser, on your own server.**

PKServer is a self-hosted web app that runs in Docker next to [RomM](https://github.com/rommapp/romm). It opens the saves you already have there and shows every party and box, on your phone or your computer. It is a web fork of [PKForge](https://github.com/sofianeelhor/PKForge), the Android save editor, and runs on [PKHeX.Core](https://github.com/kwsch/PKHeX).

<p align="center">
  <img src="docs/pkserver/between-games.png" alt="A FireRed box and a Platinum box side by side" width="100%" />
</p>

<p align="center">
  <img src="docs/pkserver/home.png" alt="The list of games, each with its party" width="24%" />
  <img src="docs/pkserver/boxes.png" alt="The party and a box of FireRed on a phone" width="24%" />
  <img src="docs/pkserver/edit.png" alt="Editing a Pokémon's stats" width="24%" />
  <img src="docs/pkserver/pokedex.png" alt="The Pokédex, with what is missing" width="24%" />
</p>

> [!WARNING]
> **This is a beta, used by one person so far.** Keep your own backup of any save you care about. PKServer works on a copy of your saves and can undo what it did, but it has not been tried on many setups or on every ROM hack.

> [!CAUTION]
> **There is no login.** Anyone who can reach the page can change the saves in it. Keep it on your home network or a private VPN such as Tailscale, and never open its port to the internet.

## What it does

- **Every save in one place.** Party, boxes and a map of all boxes, made for a phone first.
- **Move or copy between games**, directly or through the bank. Drag with a finger or the mouse, or pick up to 120 at once. A preview shows what changes before anything is written.
- **A bank of your own.** Keep Pokémon outside the saves, with named boxes, tags, favorites and a duplicate finder.
- **Adapt to the other game.** When a Pokémon does not fit, PKServer says why and offers a version that does, at its level, at level 5 or hatched from an egg.
- **Edit** species, moves, IVs, EVs, nature, ability, item, origin and more, with a legality check that explains itself.
- **Pokédex and search** across all your games, with what is missing and where to find it.
- **Bag, money, trainer, Mystery Gift and event tickets**, where the game's format is known.
- **RomM both ways.** New saves come in by themselves. Saves go back only when you press the button, as a new version.

In English, Portuguese and Spanish.

## Games

| | Open | Change |
|---|---|---|
| Ruby, Sapphire, Emerald, FireRed, LeafGreen | Yes | Yes |
| Diamond, Pearl, Platinum, HeartGold, SoulSilver | Yes | Yes |
| Black, White, Black 2, White 2 | Yes | Yes |
| Gold, Silver, Crystal | Yes | No, only copy out of them |
| ROM hacks PKForge knows, such as Emerald Seaglass, Lazarus, Unbound, Radical Red, and Heart & Soul | Yes | Yes, with limits that the app shows |
| Platinum Emerald | Yes | Yes, still being tested in the game |
| Other ROM hacks | Sometimes | Only when the save format is recognized |

Hacks with invented Pokémon (fakemon) are not supported. Save states are not read: save inside the game.

## How it protects your saves

- It works on **a copy**. Your RomM folder is only ever read.
- Before every change it keeps a dated copy of each file involved. **History** undoes the whole operation.
- Each new file is checked before it replaces the old one. A move between two saves finishes on both or on neither.
- It refuses to write if the file changed since you opened it.

Close the game before you send a save back to RomM, or the emulator may write over it.

## Install

You need Linux, Docker with Compose, and RomM running in Docker on the same machine. The first build takes a while.

```bash
git clone -b visual-azul https://github.com/claudio-radio/PKServer.git
cd PKServer
bash deploy/instalar.sh --escrita
```

The script finds RomM, copies its saves to `~/pkserver-copias` and starts the app at `http://YOUR-SERVER:8099`. Its messages are in Portuguese for now.

| Command | What it does |
|---|---|
| `bash deploy/instalar.sh --verificar` | Only shows what it found. Changes nothing |
| `bash deploy/instalar.sh` | Installs in read-only mode |
| `bash deploy/instalar.sh --escrita` | Installs with moving and editing, always on the copy |
| `bash deploy/instalar.sh --romm` | Turns on the "Send to RomM" button. Asks for a RomM API token |
| `git pull && bash deploy/instalar.sh --app` | Updates the app and keeps your saves and bank |

Include `~/pkserver-banco` in your backups: that is your bank.

Without RomM, copy `deploy/.env.example` to `deploy/.env`, point `SAVES_DIR` to a folder of saves and run `sudo docker compose up -d --build` inside `deploy`. That gives you the read-only mode.

The [full manual](deploy/README.md) is in Portuguese.

## Found a problem?

[Open an issue here](https://github.com/claudio-radio/PKServer/issues). Please do not report PKServer problems to PKForge or PKHeX: this is a separate project and their authors do not maintain it.

## Credits

- [PKForge](https://github.com/sofianeelhor/PKForge) by sofianeelhor: the engine adapters, the ROM hack support and much more that PKServer stands on. Its [original README](docs/PKFORGE.md), with the full list of credits, is kept here. To support its author, see [Ko-fi](https://ko-fi.com/pkforge).
- [PKHeX](https://github.com/kwsch/PKHeX) by Kaphotics and contributors, and the [Auto Legality Mod](https://github.com/santacrab2/PKHeX-Plugins).
- [Pokémon Showdown](https://pokemonshowdown.com) and its sprite artists. See the [sprite attribution](src/PKForge.App/Resources/Showdown/ATTRIBUTION.md).
- [RomM](https://github.com/rommapp/romm), which PKServer works beside but is not part of.

The code PKServer adds was written with Claude, an AI model by Anthropic, and the commits say so.

## License

GPLv3 or later, like PKForge and PKHeX. See [LICENSE](LICENSE). Fonts and art keep the licenses of their authors.

Not affiliated with Nintendo, Creatures Inc., GAME FREAK or The Pokémon Company. Pokémon names and sprites belong to them. No ROMs or saves are included.
