# Multi-track SMF input (strict format 0/1 subset)

独立モジュール `SmfMultiTrackReader.Read(byte[] data, int sampleRate=48000)`。既存のformat0 APIと実装を変更していません。実アプリ・音源・UIへの統合、他DAW実ファイル検証は未実施。固定音程の合成テストデータのみを使用し、音声・楽曲の取得や再生は行いません。

## 扱える範囲
- MThd(長さ6)、PPQ 1～32767、format 0（1トラック）、format 1（1～256トラック）。宣言されたトラックを正確に消費し、余分なチャンク・不正境界・EOT不足を拒否。全サイズ16 MiB、合計300000イベント、100000ノート、テンポ点65536（既定テンポ補完後を含む）、Int32 tick。
- 各トラック独立のrunning status（メタで解除）、Note On/Off（velocity 0のNote Onを含む）、最大4byte VLQ。未終了音や同トラック同音重複を拒否。
- format 1 conductorはtrack0。明示的なテンポと拍子はtrack0に限定。テンポ点は昇順で同tick重複拒否。初期拍子変更・重複拒否。明示テンポがtick0になければ120BPMを補完、拍子不在は4/4。既定値を使ったかフラグで判別。
- `MultiTrackSmf.GetNotes()` は元トラック番号付き不変ノート配列のコピー（開始tick、track、channel、pitch順）、`GetTracks()` は各トラックEOT tickとスキップしたメタ数を保持。明示tempo/meter由来はtrack0。異なるトラックの同一channel/pitchの重複区間はMIDI1発音競合を避けるため拒否。同tickの前音終了・次音開始は許容、異なるchannelまたはpitchは許容。
- 未知メタは長さ検証してスキップ（数を返し、lossless importではない）。非ノートchannel events（CC・program change等）、SysEx、SMPTE、format2、途中拍子、conductor以外のtempo/meter、重複tempo、悪性入力は理由付きInvalidDataExceptionで拒否。
- format 1出力、リッチMIDI機能、トラック楽器名保持、実際のMIDI機器の発音、外部DAWのMIDIファイル互換性は後続。既存format0のSmfReader/SmfWriterはそのまま。

## 独立テスト（Framework）
```powershell
New-Item -ItemType Directory -Force out | Out-Null
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /platform:x64 /out:out\SmfMultiTrackTests.exe midi-domain\MidiDomain.cs midi-domain\SmfReader.cs midi-domain\SmfMultiTrackReader.cs midi-domain\SmfMultiTrackTests.cs
if ($LASTEXITCODE -ne 0) { throw "Compile failed" }
& .\out\SmfMultiTrackTests.exe
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
```
Windows Frameworkで136チェック成功。合計制限の境界、悪性チャンク、トラック競合と連結、テンポ/拍子、全切り詰め、format0従来Reader比較。独立.NET 10 csprojとCIも追加。
