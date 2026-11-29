# Natural kiosk voice (Face attendance gate tablet)

The gate tablet used to speak with the browser's own text-to-speech voice, which sounds robotic. A school can now choose a natural, human-sounding Bangla voice - including a
**cloned voice** (for example the principal's) - on **Attendance > Face settings > Gate tablet voice**.

## How it works

```
tablet (kiosk.js) --POST /face-api/kiosk/tts {text, lang}--> Web (forwards, no key) --> SyncApi api/face/kiosk/tts (device token X-Face-Device)
                                                                        |  1. cache hit?  App_Data\face-voice\{school}\{xx}\{sha256}.mp3  -> file read, no cost
                                                                        |  2. else: school's allowance, then ONE provider call (Azure / ElevenLabs / VoiceStudio)
                                                                        '-> MP3 -> tablet keeps it too (memory + Cache Storage "kiosk-voice-lines-v1") and plays it with an <audio>
```

* The provider keys exist **only** in the SyncApi config (`appsettings.Secrets.json` or environment variables, section `FaceVoice`). They never go to the database, the Web server, the browser or a log.
* Every sentence is generated **once per school + provider + voice + language + text** and kept on disk; the same name on the next day costs nothing and plays instantly.
* Background preparation: the fixed lines ("already marked", "not marked", ...) are prepared once per voice; with the tick **Prepare everybody's name in advance** the "thank you, name" line of every enrolled person is prepared once.
  The tablet also fetches the line the moment a face is recognised, so it is there when the punch is answered.
* If the natural voice cannot speak in time (offline, no key, daily allowance used, provider down, first time a name is heard and the provider is slow - the tablet waits at most 2.5 s) the **browser voice says the same sentence**,
  and the beep is the last fallback. The announcement text rules are unchanged (name, schedule label, exit, late, duplicate).
* Allowance: a school may have `FaceVoice:DailyCharsPerSchool` (default 40,000) NEW characters generated per day; cached lines are free. A failed generation is not charged.

## Which provider (researched 27 Oct 2026)

| | Quality in Bangla | Clone a voice | Cost | Notes |
|---|---|---|---|---|
| **Azure AI Speech** `bn-BD-NabanitaNeural` (f), `bn-BD-PradeepNeural` (m), `bn-IN-TanishaaNeural`, `bn-IN-BashkarNeural` | natural, clear, a "news reader" voice | no (custom neural voice needs Microsoft's approval) | **500,000 characters a month free (F0)**, then about 16 USD per million | cheapest, most stable, recommended default |
| **ElevenLabs** `eleven_v3` (the model that supports Bangla; `eleven_multilingual_v2` / flash do not) | most human, expressive | **yes** - Instant Voice Cloning from 1-2 minutes of recording (paid plan, Starter and up); a clone made in any language speaks Bangla | API about 0.08 USD per 1,000 characters (0.04 flash) or the plan's monthly credits; Starter is about 5 USD a month | best for "the principal's own voice" |
| **VoiceStudio** (open source, runs on your own machine, `POST /v1/audio/speech`, OmniVoice engine, Bangla in its 600+ languages, cloning from 5-15 s of speech) | good, depends on the engine | yes | free (your electricity / a GPU is strongly recommended) | very new project - try it first; its Windows-server install was not verified here; check the model licence before commercial use |
| Google Cloud TTS `bn-IN-Wavenet-A..D` | decent, Indian Bangla accent | no | 4 million characters free, then 4 USD per million | not implemented (the Azure path covers the same need) |
| Coqui XTTS-v2 | - | - | - | **no Bangla** among its 17 languages; licence is non-commercial |
| Meta MMS-TTS `mms-tts-ben` | robotic | no | free | licence **CC-BY-NC (non-commercial)** |
| Piper `bn_BD-google-medium` | medium, 16 speakers | no | free, CPU only | runs fine on Windows; can be used through the "VoiceStudio / OpenAI compatible" slot if wrapped in an OpenAI compatible server |

**Recommendation:** start with **Azure** (free, natural voice, zero setup per school). Choose **ElevenLabs** for the schools that want a cloned voice. Keep VoiceStudio as a free option for your own server.

Rough size: one school with 500 people, line of about 50 characters = about 25,000 characters ONCE (names) - inside the Azure free tier many times over, about 1-2 USD on ElevenLabs. Prices are from the providers' pages on the research date; check them before you commit.

## What to set up

1. **Run the database script once** (idempotent, preview by default): `Database\Face_Voice_Migration.sql` (set `@Apply = 1`). It adds 6 optional columns to `Hybrid_Face_Setting`.
   Without it everything keeps working with the browser voice; the settings page shows "run Face_Voice_Migration.sql".
2. **Create the keys** and put them in `appsettings.Secrets.json` of the SyncApi (copy `appsettings.Secrets.example.json`), or set environment variables such as `FaceVoice__Azure__Key`:
   * Azure: portal.azure.com > Create a resource > **Speech** (F0 free) > Keys and Endpoint: `FaceVoice:Azure:Key`, `FaceVoice:Azure:Region`.
   * ElevenLabs: elevenlabs.io (paid plan for cloning) > API Keys: `FaceVoice:ElevenLabs:ApiKey`. Clone the voice (Voices > Add a new voice > Instant Voice Clone), copy its **Voice ID**.
   * VoiceStudio (optional): `FaceVoice:VoiceStudio:BaseUrl` (e.g. `http://127.0.0.1:3900/v1`), `FaceVoice:VoiceStudio:ApiKey`.
   The file is watched: no restart is needed after a key change. A value that still starts with `YOUR_` counts as not set.
3. **Publish** the SyncApi (it creates `App_Data\face-voice`, give the app pool write access like `App_Data\face-proof`) and the Web (the `/face-api/kiosk/tts` forwarder, the kiosk files and the Face settings page).
4. On **Face settings > Gate tablet voice** choose the service, (for ElevenLabs / VoiceStudio) type the Voice ID, tick the permission box, press **Listen to the voice**, save.
   The tablet picks it up within a minute (its config poll) - or reload the kiosk once.

## Consent for a cloned voice

Clone only your **own** voice or the voice of a person who **agreed** (ideally in writing). A custom voice (ElevenLabs / VoiceStudio voice ID) cannot be saved without ticking the permission box; the admin's name and the time are stored
(`VoiceConsentBy`, `VoiceConsentAt`), they are renewed when the voice ID changes, and the tablet never uses a custom voice without the tick. ElevenLabs forbids cloning a voice without permission and requires you to hold the rights.
A school that uses a voice of somebody else without permission is responsible for it.

## Checks

* `Tools\FaceVoiceCheck`: `dotnet run` (mocked providers: request shapes of the three APIs, cache per school + voice, allowance, error mapping, key hygiene, parallel requests; plus the migration and the store in a rolled-back transaction on a local EduHybrid).
* `Tools\FaceVoiceCheck\kiosk-voice.test.mjs`: `node kiosk-voice.test.mjs` (the tablet side: same sentence as the browser voice, cache, offline, slow line, fallback, latest wins, warm-up).
* A real call to Azure / ElevenLabs needs a real key and was not made in development: use **Listen to the voice** on the settings page after the keys are in place.