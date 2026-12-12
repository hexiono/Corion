# Contributing to Corion

Thanks for wanting to help. Corion is built by a small team, so every good bug report and pull request counts.

## Bugs

Open an issue with:

- your Corion version (≡ menu → About) and Windows version,
- what you did, what you expected, and what happened,
- a screenshot or short screen recording if it's about how something looks.

Security problems don't go in issues: see [SECURITY.md](SECURITY.md).

## Pull requests

1. Open an issue first for anything bigger than a small fix, so we can agree on the direction.
2. One change per pull request. Keep it small enough to review in one sitting.
3. Build in Release and run the tests for the area you touched (see [BUILDING.md](BUILDING.md)).
4. Corion's own pages are translated (English, Bosanski, Deutsch, Español): if you add text, add the English
   string to every file in `src/Corion.Shell/Pages/lang/` and translate what you can.

Every change is reviewed by a team member before it's merged. By opening a pull request you agree that your
contribution is released under the GPL-3.0.

## What we care about

- **Light.** A change that makes Corion slower or heavier needs a very good reason and a benchmark.
- **Private.** Nothing leaves the user's PC unless they asked for it.
- **Honest.** Text in the browser says plainly what happens. No dark patterns, no fake urgency.
- **Plain look.** Solid surfaces, thin borders, round corners. No glass, no glow.

## Community

Chat with the team on [Discord](https://discord.gg/coritexnetwork).
