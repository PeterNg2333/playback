# Streaming speaker diarization

The loopback worker runs pyannote segmentation 3.0 and the 512-dimensional 3D-Speaker ERes2Net base embedding model. Playback maintains the rolling PCM window and stores speaker turns and profiles in MongoDB. Browser capture uses a PCM WebSocket alongside the WAV upload queue. WASAPI capture feeds the same tracker from its local audio callback.

## Run on Windows

Use Python 3.11 and install the dependencies in a virtual environment. Download the segmentation archive from the [sherpa-onnx segmentation release](https://github.com/k2-fsa/sherpa-onnx/releases/tag/speaker-segmentation-models) and the embedding model from the [sherpa-onnx speaker recognition release](https://github.com/k2-fsa/sherpa-onnx/releases/tag/speaker-recongition-models). Place model files outside the repository.

```powershell
$models = Join-Path $env:LOCALAPPDATA 'Playback/diarization'
$python = Join-Path $models 'venv/Scripts/python.exe'
if (!(Test-Path $python)) { py -3.11 -m venv (Join-Path $models 'venv') }
& $python -m pip install -r app-temp/diarization-worker/requirements.txt
& $python -B app-temp/diarization-worker/worker.py `
  (Join-Path $models 'sherpa-onnx-pyannote-segmentation-3-0/model.int8.onnx') `
  (Join-Path $models 'speaker.onnx')
```

`speaker.onnx` is `3dspeaker_speech_eres2net_base_sv_zh-cn_3dspeaker_16k.onnx`. In the shell that runs Playback, set `$env:PLAYBACK_DIARIZATION='yes'` before starting the API. Select Meeting minutes in the Record dialog. The worker listens on `127.0.0.1:5092` and does CPU inference. Cloud Run would run it in the same service instance as Playback, with the worker port kept on loopback. The current deployment script does not install the worker.

Remembering a speaker saves a voice for the account, with one name and up to five embeddings. A voice is suggested in the groups ticked for it, starting with the group it was remembered in; "Sessions" stands for meetings without a group. Workspace settings lists every voice to rename, tick or forget, and a group's settings ticks them for that group. Moving a session keeps its links. Deleting a group takes it off each list, and a voice suggested nowhere else moves to Sessions with the group's meetings. Forgetting a voice keeps the names meetings show. Deleting a session removes its speaker rows and voice samples, and a voice goes once it has no sample and names no speaker. An API version without speakers leaves this data behind, and versions before account voices saved one copy per group, which is still read; `dotnet run --project app-temp/checks -- --speaker-repair` reports both in the localhost database and `--apply` removes or merges them. Reconnecting resumes recent unacknowledged browser frames. The existing WAV queue still saves audio during longer disconnections. Speaker labels for frames missed during a long disconnect would require a replay from the saved audio.

## Verify locally

Run the checks without paid providers. The optional replay sends PCM only to the worker on this machine and prints assigned speaker intervals. `replay.py` measures the model stage by itself. Use a local 16 kHz mono PCM16 WAV.

```powershell
dotnet run --no-restore --project app-temp/checks/Playback.Checks.csproj
npm.cmd --prefix app-temp/web run test:offline -- speaker-labels
dotnet run --no-restore --project app-temp/checks/Playback.Checks.csproj -- --speaker-store-check   # local MongoDB, playback_e2e
dotnet run --no-restore --project app-temp/checks/Playback.Checks.csproj -- --speaker-replay $wav
& $python -B scripts/08-speaker-diarization/replay.py $segmentation $embedding $wav
```

With the test API in offline mode on port `5079`, an isolated MongoDB database and the worker running, `node scripts/08-speaker-diarization/verify-api.mjs $referenceWav` checks streaming, retries, group rename and matching within the group. To also check group rename in the UI, run Vite in offline mode on port `5187` and run `node app-temp/web/test/speaker-diarization.check.mjs $referenceWav`. Pass a second argument to save a screenshot of Group settings. Use the public `0-four-speakers-zh.wav` reference from the segmentation release for both checks.
