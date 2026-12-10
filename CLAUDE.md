# FrostNova 開発メモ（Claude 用）

## Git 運用（重要）

- **タグ打ちは、ユーザーからの明示的な指示があったときだけ行う。**
  - 「コミット」「コミットプッシュ」だけの指示では**タグを打たない**。
    バージョン番号を上げることとタグを打つことは別の話として扱う。
  - タグ push は GitHub 側の CI/リリースワークフローを起動しうるため、勝手に打つと
    不要な CI 実行やエラー通知が発生する。タグを明示されたときだけ打つ。
- コミット・プッシュ自体も、ユーザーが依頼したときだけ行う。
  破壊的・外向きの Git 操作（force push、タグ/ブランチの削除など）は事前に確認する。

## NuGet パッケージ公開手順（バッチ3種）

FrostNova の各パッケージを nuget.org に公開する手順。**リポジトリルート（このファイルと同じ `FrostNova\FrostNova` ディレクトリ）をカレントにして**実行すること。

### 事前準備
1. 対象プロジェクトの `.csproj` の `<Version>` を上げる（例: `FrostNova.Core.Wpf` の `1.4.0` → `1.4.1`）。
   **`bump-version.cmd`** で上げられる（`.csproj` を書き換えるだけで、ビルド・コミット・公開はしない）。
   - `bump-version.cmd` … プロジェクトと現在の版の一覧
   - `bump-version.cmd Core.Wpf` … 既定は rc（`1.4.0` → `1.4.1-rc.1`、`1.4.1-rc.1` → `1.4.1-rc.2`）。`FrostNova.` は省略可、複数指定可
   - `release`（`1.4.1-rc.2` → `1.4.1`）/ `patch`・`minor`・`major`（rc 中なら、まずその版を正式版にする）/ `patch-rc`・`minor-rc`・`major-rc` / `X.Y.Z[-rc.N]` の直接指定
   - 今より小さい版にはしない（`-Force` で許可）
2. **Release ビルド**して nupkg を生成する。出力先は `Directory.Build.props` の `PackageOutputPath = $(SolutionDir).localNuget`。
   ```
   dotnet build <対象>.csproj -c Release
   ```
   ※ Debug ビルドはプロジェクト参照になり nupkg を生成しない。必ず Release。

### 実行順（この順で起動する）
1. **`copy_nuget.exe`** — `.localNuget` の**安定版と rc**（`dev` を含む名前は除外）を `publish_packages\` へコピー。
   - 内部で `AppContext.BaseDirectory`（= exe の場所）基準でパス解決する。
2. **`delete_old_pkg.exe`** — `publish_packages\` と `.localNuget\` の両方で、パッケージ ID 毎に掃除する。
   - 安定版: **新しい 2 件だけ残す**。
   - rc（`dev` を含まないプレリリース。例 `1.6.2-rc.1`）: **最新の安定版より新しいものを 2 件まで残す**。同じ番号以下の安定版が出た rc（正式版に置き換わったもの）は削除。
   - ローカルの dev ビルド（`dev` を含む）: 従来どおり常に削除。
   - このツールは**カレントディレクトリ基準**でパス解決する（copy_nuget と挙動が異なる）。必ず `FrostNova\FrostNova` をカレントにして実行すること。別ディレクトリで実行するとそのディレクトリの `.localNuget` を誤って掃除してしまう。
3. **`upload_nuget_local.cmd`** — `NUGET_API_KEY` を設定して `upload_nuget.cmd` を呼び、`publish_packages\*.nupkg` を nuget.org へ `--skip-duplicate` で一括 push。
   - `upload_nuget.cmd` を直叩きしないこと（APIキー未設定でエラー終了する）。ラッパーの `upload_nuget_local.cmd` を実行する。
   - 既存バージョンは `Conflict`（既に存在）でスキップされ、新規版のみ実際に push される。

### rc（プレリリース）版を出す
ErCreator / WorkManage の CI は FrostNova を nuget.org から restore するため、未確定の変更でも nuget.org に出しておく必要がある。
正式版の番号を焼かないよう、確認中はプレリリース版で出す。

1. `bump-version.cmd <プロジェクト>` で `<Version>` を `1.6.2-rc.1` のように `-rc.N` 付きにする（`dev` を含む名前は copy_nuget が除外するので使わない）。
   AssemblyVersion/FileVersion は SDK が後ろ書きを外した `1.6.2.0` にする。
2. 以降は通常どおり Release ビルド → 手順 1〜3。nuget.org ではプレリリース扱いになり、既定では検索・更新に出ない。
3. 参照側（ErCreator / WorkManage）の `PackageReference` を `1.6.2-rc.1` にして確認する。
4. 確認できたら `bump-version.cmd <プロジェクト> release` で `1.6.2` にして出し直し、参照側も `1.6.2` に戻す。
   参照側の正式タグ（`-` を含まない `v*`）の CI は、FrostNova 参照に `-` 付きの版が残っていると止まる。

rc の連番は `rc.1`, `rc.2` … とドット区切りにする（`rc10` が `rc9` より前に並ぶのを避ける）。

### ⚠️ 実行に関する厳守事項
- **これらのバッチ（特に手順3の push）はユーザーの明示的な許可なしに実行しないこと。** nuget.org への公開は取り消しがほぼ不可能（unlist はできるが削除は原則不可）。
- 手順1・2はローカルのファイル削除を伴う。誤ったカレントで実行すると別リポジトリの `.localNuget` を壊すため、実行前にカレントディレクトリを必ず確認する。
- `upload_nuget_local.cmd` の1行目に **NuGet API キーが平文でハードコード**されている。コミット・共有・ログ出力時に露出しないよう注意（環境変数化を推奨）。

### 自動化環境での既知の注意点
- 3種ともコンソール待ち（`pause` / `Console.ReadKey`）で終わる。非対話実行では標準入力をリダイレクト（`< nul`）して抜ける。exe 側の `ReadKey` はリダイレクト時に例外を投げるが、本処理は例外前に完了している。
- この環境の `cmd` はカレントディレクトリのバッチ／exe を名前解決しないことがある。`call .\upload_nuget_local.cmd` のように `.\` を付けるか、対象ディレクトリを `PATH` に一時追加する。
