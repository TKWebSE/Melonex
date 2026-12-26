# M2 クリップ編集モデル（単体、アプリ未統合）

Windows PowerShell でリポジトリ直下から実行します。Windows 標準 .NET Framework 4.x の x64 csc を使い、外部パッケージや音声デバイスは不要です。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\clip-domain\build.ps1
```

out/ に ClipDomain.dll とテスト用 EXE を生成し、算術オーバーフロー検査と警告のエラー化を有効にして合成データで検証します。

```csharp
var project = new Dtm.Editing.Timeline(48000);
project.Add(new Dtm.Editing.Clip("a", "track1", "take", 96000, 0, 12000, 48000));
project.SetFades("a", 240, 240);
project.Split("a", 24000, "b");
project.Move("b", "track2", 48000);
project.Undo(); // 分割直後に戻る
```

- 時刻は全チャンネル共通の long フレーム。全素材はプロジェクトと同一レートを前提とします。Seconds は表示用です。Length は全クリップの End の最大値、空なら 0。トラック内の重なりを許可し、列挙順は未定義です。
- Clip は不変で PCM やファイルを保持しません。区間 [Start, End) は素材の [Offset, Offset + Length) に対応し、SourceLength は素材全長です。ID は空白のみ不可、大文字小文字を区別。同一 SourceId の全長は同時に存在するクリップ間で一致させます。トラックや素材の実在確認は呼び出し側の責任です。
- Trim は現在の区間をプロジェクト絶対位置で短縮します。Split は左側に元 ID を残し、右側に新 ID を使います。Duplicate は別 ID で同じ素材を参照します。Delete は参照のみを除去します。
- GainAt は絶対位置での線形倍率で区間外は 0。Gain は有限の非負値で、出力の飽和処理は含みません。フェードは両端からの距離を指定フレーム数で割った倍率です。0 は無効、1 は端の 1 フレームのみ無音、合計は長さ以内です。分割・トリム後も元のカーブを保ち、SetFades で現在の両端に再設定します。
- 単一編集スレッド向けです。成功した操作ごとに辞書を浅く複製し、Redo を破棄します。入力エラーは例外となり履歴を保持します。Undo / Redo は履歴が空なら false。履歴は無制限で、実運用への統合前にメモリ上限を決める必要があります。音声コールバックでは編集しないでください。
- UI、録音、再生、書き出し、DTM1 保存、既存 CI への接続は後続作業です。
