# 無音の VST3 ファクトリを別プロセスで検査する実証

Windows x64 向けの開発用試験。既存の plugin-catalog から独立しており、候補のパスを受け取りません。自作モジュールは InitDll、GetPluginFactory、ExitDll と IPluginFactory のクラス情報取得だけを試すためのものです。createInstance は kNotImplemented を返します。音声コンポーネントを生成できず、無音のバッファをレンダーする機能もありません。

## 実行

GitHub Actions の **Isolated VST3 fixture** を参照してください。新しい Windows 2022 ランナー上で x64 MSVC、Windows SDK、PowerShell 7 を使用します。公式インターフェースの指定コミットを _sdk/pluginterfaces にチェックアウトして次を実行します。SDKのインストールはありません。

~~~powershell
./fixture-probe/check.ps1 -SdkRoot "$PWD/_sdk"
~~~

空の一時ディレクトリに自作モジュールと2つの実行ファイルをビルドします。通常の入口は引数なしの probe.exe です。監視側が受信したクラス名、カテゴリ、CIDのメモリ上のバイト列を JSON で表示します。enabled は常に false です。試験終了時に生成物を消去します。

## 信頼境界

- 信頼対象は使い捨てのビルド環境とソース一式です。DLLは worker.exe と同じ場所の Silent.vst3 に固定し、再解析ポイントを拒否します。ビルド時にリソースに埋めたバイト列と照合し、書込と削除の共有を許さず、絶対パスと System32 限定の依存検索でロードします。
- 子には追加 capability のない AppContainer と一時プロファイルを使用します。専用 SID に対する追加のアクセス許可は一時ディレクトリ、worker.exe、Silent.vst3 の読取・実行だけです。環境変数はOSとユーザーディレクトリの固定リストのみ、継承ハンドル一覧は応答パイプの書込側だけです。子は AppContainer と Job への所属を確認します。失敗時に通常権限で再実行しません。
- 一時停止状態で起動し、1プロセス、128 MiB、ハンドルを閉じると終了する Job に追加してから再開します。5秒経過時は Job を終了して最大2秒待ちます。OSの起動・後処理全体の時間保証はありません。
- 同一ビルドの固定長 PClassInfo 1件のみを許可します。親は長さ、ID、個数指定、カテゴリと名前を照合します。テスト専用モードで不正応答、異常終了、停止を模擬し、次の正常照会を確認します。最後に一時モジュールの先頭を書き換えてロード前の拒否を確認します。
- AppContainer にはOS既定のアクセス範囲があります。同一ユーザーによる実行ファイルや親ディレクトリの差替え、特殊な再解析やOSの脆弱性への防御は保証しません。不特定バイナリを試さないでください。自動探索、一般プラグイン互換性、音源・エフェクト処理、実機、DAW連携は対象外です。

## 出典

[公式SDK](https://github.com/steinbergmedia/vst3sdk/tree/3cdf9ca5d1f5b1b21e0a86832aa4abe55607bd96) と [使用するインターフェース](https://github.com/steinbergmedia/vst3_pluginterfaces/tree/4f547e8e102b47de4a8b8aaf343c73b700786372) は MIT です。[IPluginFactory 定義](https://github.com/steinbergmedia/vst3_pluginterfaces/blob/4f547e8e102b47de4a8b8aaf343c73b700786372/base/ipluginbase.h) を参照。著作権・許諾表示は [NOTICE.txt](NOTICE.txt) に収録しました。商標・ロゴには公式の別条件が適用されます。本体のライセンスは変更しません。
