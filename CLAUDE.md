# PromptLoupe(旧名 M Viewer。Claude Code 用メモ)

AI生成画像のメタデータ(プロンプト・パラメーター)を元に、並び替え・絞り込みして閲覧する画像ビューア。Windows・Mac・Linux。
C# / Avalonia 11.3 / .NET 10。バージョンは `PromptLoupe/PromptLoupe.csproj` の `<Version>`(現在 2.2.0。2026-12-26 にリリースの準備をした。公開は Releases を見る)。2.0.0 で WPF 版(1.x、最後は 1.7.0。コードは v1.7.0 のタグに残っている)から Avalonia 版に置き換えた。1.5.0 で M Viewer から改名した(商標「MVIEW」(登録6320862、第9類・第42類)と紛らわしいため)。

詳しい記録は `docs/dev/` にある(必要なときだけ読む): `file-notes.md`(ファイルごとの詳しい説明と確認の記録)、`history.md`(経緯・完了した作業・配布の準備)。**機能を足したり直したりしたら、該当する説明を `file-notes.md` に書く。ここ(CLAUDE.md)は短く保つ。**

## 進め方

- 回答とコメントは日本語。丁寧で簡潔に。UI の文言も日本語。
- ビルドはルートで `dotnet build`(`PromptLoupe.slnx`)、実行は `dotnet run --project PromptLoupe`。変更したら**必ずビルドして、エラーがないことを確かめる**。クラウド(Linux)のセッションでもビルドできる。SDK は `curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh && bash dotnet-install.sh --channel 10.0 --install-dir /root/.dotnet` で入れる(`/usr/local/bin/dotnet` が `/root/.dotnet` を指している)。
- テストは `dotnet test`(共通部分 `PromptLoupe.Core` だけが対象。画面のテストはない)。テスト用の画像は、テストの中でバイト列から組み立てる(`TestImages.cs` / `ExifBuilder`)。メタデータの読み取りを直したら、テストも足す。
- CI は GitHub Actions(`.github/workflows/build.yml`)。main と `claude/**` へのプッシュと PR で、Linux でテスト、Windows・Linux でビルドと発行、Linux の上で Mac 向け(osx-arm64・osx-x64)の .app 作成。配布と同じ形のものを Artifacts に置く(14 日)。画面の動作までは確かめない。Mac の実行環境(macos-latest)は割り当てられずに取り消されることがあったので使わない。
- 方針(ユーザーと決めたこと): Avalonia 版一本。Windows の確認はユーザーに頼む。Linux はクラウドで確かめる(Avalonia.Headless や Xvfb)。Mac はユーザーの MacBook Pro 2016(Intel、macOS 12 まで)で確認できるが、Mac で使う予定がなければ放置してよい。**確認していない OS 向けには、確認していないことを明記して配布する**: Mac は「試験版・動作未確認」、Linux は「AI による自動の確認のみ、実機では未確認」(README とリリースノートに書いてある)。Avalonia は 11.3 系を使う(12 系も出ているが、書き方を確実に知っている 11 系にした)。コード署名はしない方針(費用に見合わないため。詳しくは `history.md`)。
- 画面の確認(クラウド)は、スクラッチに `Avalonia.Headless` と `Avalonia.Skia` を参照する小さなプログラムを作り、`MainWindow` を表示して `CaptureRenderedFrame()` で PNG に保存する(`UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })` + `UseSkia()`)。発行した単一ファイル版は、Xvfb の上で起動して `import -window root` で撮れる。日本語のフォントはコンテナに入っている(IPAGothic)。HEIC を試すには `apt-get install libheif-plugin-libde265` が要る。これらのプログラムはリポジトリに入れていない。
- リリースは `.github/workflows/release.yml`。**タグの push はクラウドのセッションからはできない**(HTTP 403。プッシュできるのは作業ブランチだけ)ので、`<Version>` を上げて main にマージするまでをこちらで行い、タグの push はユーザーに頼む(2.1.0 のとき。2026-11-08)。下書きの「変更点」の文は、こちらで用意して渡す。`v*` のタグを push すると、Windows(win-x64 の zip。Windows の上で作る)・Mac(osx-arm64・osx-x64 の .app の zip)・Linux(linux-x64 の tar.gz。実行の権限を残すため)を、自己完結型・単一ファイル(約 47MB。ライセンス文も exe に入っていて、配布物は exe だけ)で作り、Releases に**下書き**で載せる。タグと `<Version>` が違うと失敗する。公開は人が GitHub の画面で行う。リリースノートの雛形(OS ごとの確認状況・起動の仕方)は release.yml の中。
- 画面の見た目やドラッグ操作などは、実行しても確認しきれない。ユーザーに確認してもらう項目として、作業の最後に挙げる。
- ユーザーが「動いた」と言うまで、「動く」と断言しない。
- 機能を足したら、`PromptLoupe/Help.txt`(使い方)と `README.md` も更新する。バージョンを上げるときは `PromptLoupe/PromptLoupe.csproj` の `<Version>` を変える。
- EXIF 回転・TIFF・HEIC の確認用画像は、ユーザーが実物を持っていないので Pillow で作って渡す(リポジトリには入れていない。回転の処理を触るときは作り直す)。確認済みの範囲は `history.md`。

## ファイル構成(要点だけ。詳しくは `docs/dev/file-notes.md`)

| ファイル | 役割 |
|---|---|
| `PromptLoupe.Core/` | OS に依存しない共通部分(`Metadata/`・`PromptText.cs`・`AppSettings.cs`・`TagDictionary.cs`・`FolderPath.cs`・`FileChanges.cs`・`NaturalComparer.cs`・`ArchivePath.cs`・`ArchiveStore.cs`)。名前空間は `PromptLoupe` / `PromptLoupe.Metadata` |
| `PromptLoupe.Tests/` | 共通部分のテスト(xUnit) |
| `PromptLoupe/` | アプリ本体(Avalonia)。`PromptLoupe.slnx` がソリューション(ルートで `dotnet build` / `dotnet test`) |
| `Metadata/MetadataReader.cs` ほか(Core) | PNG(tEXt / iTXt / zTXt)、JPEG・WebP・HEIC(EXIF)の読み取りと、生成ツールごとの解釈。`ImageMetadata`(解釈済み)、`ExifInfo`(撮影情報。GPS は `ShowGps` が on のときだけ) |
| `PromptText.cs`(Core) | 検索用の正規化(`Normalize`)、タグ分割(`SplitTags`)、重みの除去(`CleanTag`)、集計用(`TagKeys`) |
| `AppSettings.cs`(Core) | 設定。Windows は `%AppData%\PromptLoupe\settings.json`、Mac・Linux は `~/.config/PromptLoupe/settings.json`(保存先は `DataDir`) |
| `MainWindow.axaml` / `.cs` | 画面、閲覧、絞り込み、メタデータ表示、ズーム。絞り込みと並び替えは `RefreshView` で一覧を作り直す |
| `MainWindow.FileOps.cs` | 左パネルのファイル操作、一覧からのドラッグ持ち出し |
| `MainWindow.Fullscreen.cs` | 全画面(F11 / Esc) |
| `MainWindow.Panes.cs` | 左右のパネルのピン止めと自動格納(端に乗せると重ねて出す)。列の幅と `LeftPane`・`RightPane` の表示は、全画面も含めて `ApplyPanes` で決める |
| `MainWindow.PathBar.cs` | フォルダのパスの欄(パンくず・手入力・戻る進む履歴)。`OpenFolder` の最初で `OnFolderChanging` を呼ぶ |
| `MainWindow.FolderTree.cs` | フォルダツリー(左パネルの上。`ShowFolderTree` で出し入れ、既定はオフ)。ツリーにフォーカスがあるときはファイル操作のキーを働かせない |
| `MainWindow.Watcher.cs` | 開いているフォルダの見張り(`FileSystemWatcher`) |
| `MainWindow.Reload.cs` | 増えた画像を一覧に加える(`AutoAddImages`。既定はオン。表示中の画像は変えない)、再読み込み(F5・⟳。変わった画像だけを反映) |
| `MainWindow.Tags.cs` / `TagDictionary.cs`(Core) | タグの色分け、Danbooru 辞書の読み込み |
| `MainWindow.TagStats.cs` / `TagStatsWindow` | タグの集計 |
| `RenameWindow` / `HelpWindow`(`Help.txt`) / `LicenseWindow` / `MessageDialog.cs` | 名前の変更、使い方(機能を変えたら `Help.txt` も直す)、ライセンス表示、MessageBox の代わり |
| `FileItem.cs` / `ThumbnailService.cs` | 一覧の項目と並び替え / サムネイルのメモリキャッシュ(LRU。左の一覧用は 600 枚、グリッド用は 160MB) |
| `MainWindow.Grid.cs` / `VirtualizingGridPanel.cs` | 中央のグリッド表示(G)。選択のおおもとは `FileList` で、`GridList` と互いに写す。`shown` を変えるときは `suppressSelection` の中で変え、`SyncGridSelection` を呼ぶ |
| `ImageLoader.cs` / `HeifLoader.cs` / `ImagePreloader.cs` | 画像の読み込み(SkiaSharp、TIFF は LibTiff.NET、HEIC は OS の機能)と回転 / HEIC(WIC・ImageIO・libheif)/ 表示用画像の先読み。表示用画像の持ち主は `ImagePreloader`(`SetImage` では Dispose しない) |
| `PlatformShell.cs` / `FileClipboard.cs` | 既定のアプリで開く・ごみ箱・プロパティ(Windows のみ)/ ファイルと画像のクリップボード |
| `THIRD-PARTY-NOTICES.txt` / `LICENSE` | ライセンス文。exe に埋め込む。パッケージのバージョンを変えたら作り直す |
| `macos/` / `tools/make_macos_app.sh` / `tools/install_rcodesign.sh` / `tools/make_icon.ps1` | Mac 版の .app 作成(CI の Linux の上で行い、アドホック署名)、アイコン |

## 守ること・落とし穴

- **一覧は複数選択**(`SelectionMode="Extended"`)。表示中の1枚は `currentItem` で管理し、`SelectedItem` は使わない。項目をまとめて取り除くときは `suppressSelection` と `RemoveItems` を使う。削除や名前変更のあとは、フォーカスを新しい項目に移す(↑↓キーが先頭から始まるのを防ぐ)。
- **削除は既定で無効**(`AllowDelete`)。ごみ箱に移すだけで、完全削除はしない。確認ダイアログは `ConfirmDelete` で切り替え。この安全装置は外さない。
- 外からのドロップは「そのファイル/フォルダを開く」(コピーはしない)。一覧から持ち出すドラッグ中は `draggingOut` で、自分のウィンドウへのドロップを無視する。
- タグ辞書は、アプリに**同梱しない**(ライセンス未確認)。利用者が読み込む。
- **配布物に別ファイルを足さない**(ユーザーの希望。2026-11-07)。ライセンス文は exe に埋め込む。LGPL などで exe に入れられない部品(HEVC のデコーダーなど)は使わず、OS の機能を使う。
- 編集の前には、ファイルを読み直す。
- Avalonia の落とし穴: `ColumnDefinition` や `ScaleTransform` に `x:Name` を付けても、コードから使うフィールドはできない(コントロールではないため)。列は `BodyGrid.ColumnDefinitions[i]`、変換はコードで作って付ける。`ListBox` の `ItemsSource` を差し替えても前の選択が残ることがあるので、`Selection.Clear()` してから選び直す(`RefreshView`)。WPF の `ListCollectionView` はないので、絞り込みと並び替えは `RefreshView` で一覧を作り直す。`Image` の `RenderTransformOrigin` の既定は中央なので `0,0` にする。`DragEventArgs.Data` は古い書き方で、`DataTransfer` を使う。クリップボードも `DataTransfer` / `DataTransferItem` と `ClipboardExtensions`(`TryGetFilesAsync`・`SetBitmapAsync`・`DataFormat.CreateBytesPlatformFormat` など)を使う。`IStorageFile` は自分で実装できない(`NotClientImplementable`)ので、パスからは `StorageProvider.TryGetFileFromPathAsync` で作る(デスクトップではすぐ終わる)。チェック付きのメニュー(`ToggleType`)は、クリックの処理で設定から `IsChecked` を付け直す(自動で切り替わるかどうかに頼らない)。
- Avalonia 11.3.22 の、OS ごとのクリップボードとドラッグ(2026-11-05、パッケージの中身を逆コンパイルして確認):
  - クリップボードのファイルは、Windows は CF_HDROP、Linux(X11)は `text/uri-list`、Mac は `public.file-url`。画像(`DataFormat.Bitmap`)は、Windows は DIB・DIBV5・PNG、Linux は `image/png`、Mac は PNG。任意の形式は `CreateBytesPlatformFormat`(Windows は `RegisterClipboardFormat` の名前、Linux は MIME、Mac は UTI)。
  - Mac の Finder には、クリップボードで「移動」を伝える決まりがない。Finder に貼り付けるとコピーになる(このアプリの中で貼り付けたときだけ移動)。
  - **ほかのアプリへのドラッグは、Windows(OLE の `DoDragDrop`)と Mac だけ**。Linux(X11)にはドラッグ元の実装がなく、アプリの中だけのドラッグ(`InProcessDragSource`)になるので、Linux では一覧からの持ち出しを始めない(`CanDragOut`)。
  - 一覧の項目の選択は `ListBoxItem.OnPointerPressed`(押した時点)で変わる。複数選択のうち1枚をつかんでドラッグできるように、`FileList` にトンネルで `PointerPressed` を付け、その場合だけ `Handled` にして選択を変えない(離したときに1枚だけにする。WPF 版の `pendingSingle` と同じ)。
  - Windows の Avalonia はキーの表示名を持たず、`KeyGesture` の Enter が「Return」と表示される。そのため、プロパティのメニューには Alt+Enter を出していない(キーは効く)。
  - **Windows では開いているファイルを消せない**(Linux は消せるので、CI・クラウドでは気づかない)。`ArchiveStore.CloseAll()` は書庫を閉じるのを裏で行うので、すぐあとに書庫のファイルを消すテストは `CloseAll(wait: true)` にする(ユーザーの Windows の `dotnet test` で失敗した。2026-11-08)。
- Headless のクリップボードはメモリ上の仮のもの(アプリの処理は確かめられるが、OS との連携は確かめられない)。Xvfb で X11 のクリップボードを2つのプロセスで受け渡す確認も試したが、文字だけでも受け渡せなかった(この環境の問題と判断。2026-11-05)。

## 既知の制限・未対応

- PixAI は対応しない。ダウンロードした PNG・WebP にメタデータが一切入っていない(PNG は IHDR・IDAT・IEND のみ。2026-11-01 に実物で確認、ユーザーも Web で同じ情報を確認)。ステルス PNGInfo(画素の最下位ビット)にも何も入っていない(RGBA だがアルファはすべて 255。2026-11-03 に実物 4 枚で確認)。NovelAI のステルス PNGInfo(`stealth_pngcomp`)への対応は見送り。NovelAI の画像は tEXt にも同じ情報があり、今のままで読めるため。GIF は先頭フレームのみ。TIFF は先頭ページのみ。TIFF の撮影情報(Exif)は未対応。HEIC は OS の機能(`HeifLoader`)次第(Windows は拡張機能、Linux は libheif のプラグインが要る)。Linux では、一覧からのドラッグ持ち出しができない(Avalonia 11.3 の制限)。
- 見送り: 虫眼鏡(部分拡大)。

## 現状と次にやること

- 2.1.0 まで公開済み(ユーザーが GitHub の画面で公開)。2.2.0 は 2026-12-26 に準備した(増えた画像の自動追加・グリッド表示・パネルの自動格納・検索対象のシード値とリクエストタイプなど。PR 15・18・20〜26)。タグの push と公開はユーザーが行う。直近の機能(パスの欄・フォルダツリー・フォルダ名の色分け・右パネルを隠す・書庫の閲覧など)は、Windows でユーザーが確認済み、Mac は未確認。記録は `history.md`。
- Mac・Linux の利用者からのフィードバック(Issues)を待つ。
