# MIDI domain prototype (M3)
独立した純粋 C# モジュールです。現時点では本体のUI、再生エンジン、プロジェクト保存には統合していません。外部依存なし。Windows標準.NET Framework 4.x のコンパイラで検証しました。独立した.NET 10テストプロジェクトとWindows CIを追加しました。ローカルPCには.NET 10 SDKなし。CI結果は別途確認してください。

## API
- `Note(pitch, velocity, startTick, length, channel)`：0～127音程、1～127ベロシティ、0～15チャンネル、整数tick、正の長さ。Noteは不変。
- `TempoPoint.FromBpm(tick, bpm)`：SMFの1～0xffffff microseconds/quarterに丸める。テンポマップはtick 0から昇順、PPQ 1～32767。
- `TempoMap(ppq, sampleRate, tempo)`：各区間の時間をdecimalで累積してからtick↔sample frameを最近傍へ丸める。sample rate 8000～384000。複数tickが同じframeになる設定で完全な逆変換は保証しない。
- `Meter(numerator, denominator).TicksPerBar(ppq)`：一定拍子。整数tickにできない組み合わせを拒否。拍子マップ未対応。
- `Grid.QuantizeStart(note, step)`：最近傍グリッドへ開始tickを移動、長さは維持。同距離なら後ろ。衝突回避は呼び出し側。
- `SmfWriter.Write(tempo, meter, notes)`：SMF format 0、PPQ、テンポメタ、拍子メタ、Note On/Off、End Of Trackのbyte[]。同一音程・チャンネルの重複を拒否、境界でオフをオンより先に記録。delta 0～0x0fffffff、最大100000ノート、最大65536テンポポイント。ファイル書込は呼び出し側。format 1、SMPTE、プログラム変更、CC、MIDI機器/音源、ピアノロール、ドラムUI、再生は後続。

## 独立テスト
リポジトリルートで Windows PowerShell：
```powershell
New-Item -ItemType Directory -Force out | Out-Null
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /platform:x64 /out:out\MidiDomainTests.exe midi-domain\MidiDomain.cs midi-domain\MidiDomainTests.cs
if ($LASTEXITCODE -ne 0) { throw "Compile failed" }
& .\out\MidiDomainTests.exe
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
```

合成の単一固定音程データを用い、テンポ境界・120/60/180 BPM・逆変換・量子化・異常値・SMF byte列と制限を検証する。実機発音や他DAWでのSMF importは未確認。

## SMF読み込み（追加）
`SmfReader.Read(byte[] data, int sampleRate=48000)` はSMF format 0・1トラック・PPQのみ受理し、TempoMap、Meter、Note配列（コピー取得）、未対応メタのスキップ件数を返す。外部ファイルパスや音源を扱わない。Note On/Off（velocity 0のNote Onを含む）とそのrunning statusを対応。メタイベントによりrunning statusを解除する。テンポがない開始区間は120 BPM、拍子未記録時は4/4とする。初期拍子のみ対応し途中変更・重複は拒否。Note Off速度は保持しない。未対応メタはスキップし件数を返すので損失なし変換ではない。CC、プログラム変更、ピッチベンド等の非ノートchannel message、SysEx/system message、format 1/2、SMPTE、同一音程・チャンネルの重なり、未終了・未対応・不正境界やVLQは安全のため拒否。入力最大16 MiB、イベント最大300000、ノート最大100000、tickはInt32範囲、テンポポイント最大65536（tick 0の既定テンポを補う場合も含む）。EOT必須・後続データ拒否。実際の他DAWファイル互換性やUI連携は未検証。

追加の独立テスト：
```powershell
& $csc /nologo /platform:x64 /out:out\SmfReaderTests.exe midi-domain\MidiDomain.cs midi-domain\SmfReader.cs midi-domain\SmfReaderTests.cs
if ($LASTEXITCODE -ne 0) { throw "Compile failed" }
& .\out\SmfReaderTests.exe
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
```
Windows実機で既存36チェック・追加123チェック成功（独立テスト、外部音源なし）。SMF出力と読込のバイト完全roundtrip、running status、テンポ変更、境界、input truncation、異常ノート、最大イベント数など。独立CIは `.github/workflows/midi-domain-windows.yml` でFramework cscと.NET 10（Windows Server 2025）の双方を走らせる。
