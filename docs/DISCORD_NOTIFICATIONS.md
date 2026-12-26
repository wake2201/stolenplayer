# Discord notifications

Two GitHub Actions workflows post to Discord through `tools/discord-notify.ps1`. Commits, tags, drafts and edited releases never post anything.

| Workflow | Starts when | Posts to |
|---|---|---|
| **Discord release notifications** (`discord-release.yml`) | a GitHub release or pre-release is published | announcements, changelog, downloads |
| the same workflow, started by hand | **Run workflow** (test mode) | nothing, or one chosen channel, marked `[TEST]` |
| **Discord development update** (`discord-development.yml`) | **Run workflow** | development |

## Configuration

Repository secrets (**Settings → Secrets and variables → Actions**), each a webhook URL from **Discord channel settings → Integrations → Webhooks**:

| Secret | Channel | Content |
|---|---|---|
| `DISCORD_ANNOUNCEMENTS_WEBHOOK` | Announcements | version, summary, release link |
| `DISCORD_CHANGELOG_WEBHOOK` | Changelog | complete release notes, in numbered parts if they are too long for one message |
| `DISCORD_DOWNLOADS_WEBHOOK` | Downloads | version, release files, Nexus Mods link |
| `DISCORD_DEVELOPMENT_WEBHOOK` | Development | development updates and test messages |

Optional repository **variable** (same page, tab **Variables**):

| Variable | Effect |
|---|---|
| `DISCORD_RELEASE_ROLE_ID` | This role is notified by the announcement of a published release. Without it nobody is notified. |

To get the ID, switch on **Developer Mode** in Discord, then right-click the role → **Copy Role ID**. Use a role members choose themselves, never the server ID (that is the ID of @everyone). An ID that is not 17 to 20 digits fails the announcement before anything is posted.

- Name, colours, footer and the Nexus Mods link are constants at the top of `tools/discord-notify.ps1`. The avatar is the one set on each webhook in Discord; use the same picture for all four.
- Use the plain webhook URL without `?thread_id=` or other parameters.
- A webhook URL works like a password. If one leaks, delete the webhook in Discord, create a new one and replace the secret.

### Release maturity

`$Maturity` at the top of `tools/discord-notify.ps1` says how normal releases are labelled. It is now `alpha`.

| Value | Release type | Title |
|---|---|---|
| `alpha` | Public alpha | StolenPlayer v0.1.12 is available (public alpha) |
| `beta` | Public beta | StolenPlayer v0.1.12 is available (public beta) |
| `stable` | Stable release | StolenPlayer v0.1.12 is available |

When the project leaves the alpha, change the value in a commit before tagging that release. The value belongs to the tagged commit, so running an older release's job again keeps its label. It is independent of GitHub's pre-release tick.

## Publishing a release

Publish the release as usual, with the files attached before publishing. The workflows must be part of the tagged commit: GitHub runs the version stored under the tag, so a tag on an older commit posts nothing.

- **Summary:** the announcement uses the first paragraph of the release notes and up to five points of the first list. Write those two for players.
- **Pre-release:** tick **Set as a pre-release**. The messages then have a "Pre-release:" title, a grey bar instead of the amber one and a warning. A tag such as `v0.2.0-alpha.1` counts as a pre-release even without the tick.
- Pre-releases never notify the role.
- Turning a pre-release into a normal release later posts nothing, and neither does editing one.
- A release published by another workflow with the default `GITHUB_TOKEN` does not start this one (a GitHub rule).

## Test mode

**Actions → Discord release notifications → Run workflow.** Enter an existing tag or leave it empty for the latest release that is not a pre-release, then choose a destination:

| Destination | Result |
|---|---|
| `none` (default) | Preview only: the run summary shows the exact messages. Discord is not contacted and the job gets no webhook. |
| `development` | All three messages go to the development channel. |
| `announcements`, `changelog` or `downloads` | That channel's own message goes to that channel, and nothing goes anywhere else. |

Every test message has `[TEST]` in the title and starts with "TEST MESSAGE - not a real release." Tests notify nobody. The preview cannot tell whether a webhook works; a test message to its channel can. A manual run cannot send real release messages.

The buttons appear once the workflows are on the default branch. Logs and summaries of this public repository are visible to everyone.

Preview on a PC, without secrets:

```powershell
.\tools\discord-notify.ps1 -Channel changelog -Tag v0.1.12
```

## Development updates

**Actions → Discord development update → Run workflow**, then enter title and message. Markdown works. GitHub offers a single-line box, so write `\n` for a new line; write `\\n` where a text really contains `\n`, for example `BepInEx\\notes`. **Preview only** does not contact Discord.

## Errors

- **Rate limits:** the script waits as long as Discord asks. Above five minutes the job fails.
- **Server and network errors:** up to six attempts with growing pauses. If a connection breaks after Discord has stored a message, the retry can post it twice.
- **Other errors** (deleted webhook, rejected message) fail at once. The run shows the reason, never the webhook URL or its token. A preview has no access to them.
- Each channel has its own job, so **Re-run failed jobs** repeats only the failed one. If a long changelog stopped halfway, the error says how many parts were posted; delete those in Discord first, because the job starts again with part 1.

Mentions are switched off in every message, so `@everyone`, roles and users in release notes notify nobody. The only exception is `DISCORD_RELEASE_ROLE_ID` in the announcement of a published release that is not a pre-release.

## Checking changes

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\discord-test.ps1
```

The test uses a local stand-in for Discord and GitHub and is part of `tools\build.ps1 -Test`. Check the workflow files with [actionlint](https://github.com/rhysd/actionlint).
