# Basic synth domain (M3)
単純なシンセの基礎エンジン。アプリ、MIDIドメイン、出力機器への接続は未実装です。音声データの生成機能そのものを実装していますが、動作検証は固定音程の合成信号の数値テストのみで、実際の出音は再生していません。外部依存なし。

## 契約
- `BasicSynth(sampleRate, polyphony, waveform, attackMilliseconds, releaseMilliseconds, gain)`：sample rate 8000～192000、1～64ボイス、Sine/Triangle、attack/release各1～1000 ms、gain 0～1。標準48kHz、16ボイス、sine、5/10 ms、0.25。
- ノート音高0～127（等分律A4=440Hz。ただし基本周波数がNyquist以上となる音程は拒否）、velocity 1～127、channel 0～15。NoteOn重複は同音程/チャンネルで保持中ならfalse。velocity 0のNoteOnは呼び出し側がNoteOffへ変換する。最大ボイス使用時はfalseで破棄（release tailを含む。voice stealingなし）。
- NoteOffは同音程・同チャンネルの保持音にreleaseを開始し、未保持ならfalse。保持音のない状態でAllNotesOffは無操作。`AllNotesOff()` / `AllNotesOff(channel)` はsoft note-off、release tailは継続。
- `Render(float[] output, int offset, int frameCount)` は最大16384フレーム、範囲内のみ上書きするmono出力。加算後は[-1,+1]へ飽和。範囲外入力は状態・出力を変えず拒否。Renderは新規配列、ロック、I/Oなし。実際のリアルタイム性能は未検証。
- `Position` は処理済みsample frame（long）。イベントは次のRenderの冒頭に反映、中間イベントはイベント位置でブロック分割。Render分割による出力変化なし。`Reset(position)` は全ボイス即時停止（releaseなし）しPositionを設定。過去ノート状態の復元は行わない。単一ownerが直列呼び出し。スレッドセーフではない。
- Triangleは簡易・非bandlimitedで高域aliasingあり得る。sine推奨。音色、ポリフォニック発音、音量処理の実証を優先。録音、MIDI機器、ピアノロール、波形の実音確認、音源プラグイン、より高度なエンベロープ、発音タイムライン／デバイス統合は後続。

## Windows Frameworkの独立テスト
リポジトリルートで PowerShell：
```powershell
New-Item -ItemType Directory -Force out | Out-Null
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /platform:x64 /out:out\BasicSynthTests.exe synth-domain\BasicSynth.cs synth-domain\BasicSynthTests.cs
if ($LASTEXITCODE -ne 0) { throw "Compile failed" }
& .\out\BasicSynthTests.exe
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
```

Windowsの独立65チェック成功。固定音程の周波数・サンプルレート・attack/release・無音・velocity・音量・ボイス上限・複数チャンネル・All Notes Off・リセット・飽和・ブロック分割一致・異常入力・バッファ境界・時間値overflow。専用.NET 10テストプロジェクトも用意。CIは独立ワークフローで検証します。
