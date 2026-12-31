# SharePoint 対応の動作確認

本物の SharePoint で `FrostNova.Core.ExcelWork.SharePoint` を試すプログラムです。指定したフォルダーに新しいファイルを
2 つ作り、それだけを読み書きします。既存のファイルには触りません。

## 用意

1. .NET 10 SDK を入れる（入っていれば不要）。

   ```powershell
   winget install Microsoft.DotNet.SDK.10
   ```

2. SharePoint に空のテスト用フォルダーを作り、「リンクのコピー」でアドレスを取る。
3. サインインの方法を決める。会社の規則に合うか、先に管理者へ確認してください。
   - **アプリの登録を使う:** Microsoft Entra 管理センターでアプリを登録し、「モバイル アプリケーションとデスクトップ アプリケーション」に
     リダイレクト URI `http://localhost`、委任されたアクセス許可に `Files.ReadWrite.All` を追加する。アプリ ID とテナント ID を使います。
   - **アクセストークンを貼り付ける:** [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer) に会社のアカウントでサインインし、
     `Files.ReadWrite.All` に同意して、「アクセス トークン」をコピーする。約 1 時間で切れます。トークンはパスワードと同じ扱いにし、人に渡さないでください。

## 実行

このフォルダーの `sharepoint-check.cmd` をダブルクリックします。ビルドから起動まで行うので、あとは画面の質問に答えます。
初回は NuGet パッケージのダウンロードに数分かかります。

手順 1～9-2 は自動、10 からはデスクトップ版の Excel でファイルを開いて試します。ロックが解けるのを待つ手順（9-2、13）は数分かかることがあります。

## 結果

このフォルダーの `sharepoint-check-result.txt` に入ります。アドレス、氏名、トークンは書き込みませんが、画面の様子を聞く質問への
回答はそのまま入ります。**このリポジトリは公開されている**ので、中身を見てからプッシュしてください。

```powershell
git add Sample/FrostNova.Core.ExcelWork.SharePoint.Check/sharepoint-check-result.txt
```

```powershell
git commit -m "test: add SharePoint check result"
```

```powershell
git push
```

終わったら、名前が `FrostNova確認-` で始まるファイルを SharePoint から削除してください。
