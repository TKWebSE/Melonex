# 手動プラグイン候補リスト（Windows / .NET 10）

DAWとは別のCLIです。ユーザーが明示した .vst3 ファイルまたは同名拡張子のバンドルディレクトリを、指定順で一時的に一覧化します。フォルダー列挙、ファイル内容の読み取り、コードのロード、音声処理、外部通信、登録の永続化はありません。空の項目でも候補になります。

## 実行例

リポジトリ直下で、例のパスを手元の候補に置き換えます。SDK以外のパッケージは不要です。

~~~powershell
dotnet build plugin-catalog -c Release
$cli = '.\plugin-catalog\bin\Release\net10.0-windows\Catalog.exe'
$items = @('C:\Plugins\Example.vst3','C:\Plugins\Other.vst3')
& $cli @items
& $cli --select 2 @items
~~~

JSONのキーは小文字始まりのcamelCaseです。ルートは status、enabled、candidates、各候補は number、selected、path、isDirectory です。旧版の Path と IsDirectory は path と isDirectory に変更しました。number は1始まりです。同じ並びで再指定すると選択した1件だけ selected が true になります。常に unverified、enabled=false です。パスを含むため出力の共有には注意してください。失敗時は終了値2で部分リストを出しません。

固定ドライブの絶対パス1～64件、各1024文字まで。UNC、相対パス、代替ストリーム、予約名、再解析ポイント、オフライン属性、大小文字を無視した重複等を拒否します。属性確認だけではドライブの再割当て、別名、検査中の差替えは防げません。パスを信頼情報に転用しないでください。

## Windowsでの自動確認

リポジトリ直下で PowerShell 7 から `pwsh -File .\plugin-catalog\test.ps1` を実行します。専用SDKを使う場合は `-SdkRoot .\out\sdk` を追加します。Windows CI の realtime ジョブでも同じスクリプトを実行します。

Releaseビルドした Catalog.exe に空の一時ファイルとディレクトリだけを渡し、一覧、番号選択、JSONのキーと値、重複・不正パス・不正番号の拒否を確認します。拒否時は終了値2で標準出力が空であることも検証します。

## 次段階の接続方針（未実装）

IProbeBroker、ProbeRequest、PluginClass は将来の設計用の型です。現在のCLIはこれらを使用せず、検査処理を起動しません。

1. 明示的な検査許可を別に取り、IProbeBroker を介して1候補ずつ制限付き別プロセスへ渡す。起動前に最終パス・ファイルID・ハッシュを再検証し、バンドル内部の対象も同じ制約で確認する。DAW内ではロードしない。
2. ワーカーは最小権限、ネットワーク禁止、Job Objectによる時間・メモリ・子プロセス制限を設ける。IPCでは版・要求ID・応答長・件数・文字列・クラスIDを検証する。異常終了やタイムアウトは隔離し自動再試行しない。現状は契約型のみ。
3. 1モジュールに複数クラスがあるため、検査結果からクラスを明示選択する。プロジェクトにはクラスID・バージョン・上限付き状態を保存し、読込だけでは有効化しない。差替えや欠落時も状態を保持する。
4. 音源にはブロック内サンプル位置付きMIDI、エフェクトには順序付きfloatバスを渡す。再生と書出しで独立した処理状態を持ち、遅延補正・末尾・シーク時リセットを共通化する。音声スレッドでIPC完了を待たず、故障時は音源を消音しエフェクトをバイパスする。実時間性能は要実測。

## 一次資料

- [Steinberg SDK LICENSE](https://github.com/steinbergmedia/vst3sdk/blob/3cdf9ca5d1f5b1b21e0a86832aa4abe55607bd96/LICENSE.txt) はMIT。将来SDKを同梱する際には著作権・許諾表示を保持する。
- [公式READMEの商標・ロゴ条件](https://github.com/steinbergmedia/vst3sdk/tree/3cdf9ca5d1f5b1b21e0a86832aa4abe55607bd96#readme) と各製品の利用許諾は別途適用される。
- [公式ホスト実装](https://github.com/steinbergmedia/vst3_public_sdk/tree/master/source/vst/hosting) は将来のモジュールとクラス列挙の参考。今回SDKも外部プラグインも取り込んでおらず、アプリ本体のライセンスは変更しない。
