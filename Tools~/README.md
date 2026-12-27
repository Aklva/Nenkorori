# ねんころりのテストと VPM 配布

公開 CI はパッケージの検査を担当する。外部パッケージの実物を使うテストは、各製品を利用できる手元の Windows 環境で実行する。どちらも PowerShell 7.3 以降と Git を使用する。

## 配布物を手元で確認する

リポジトリ直下から実行する。公開用メールアドレスは配布 ZIP とリストの両方に入る。ローカルでの動作確認にはテスト用のアドレスを使える。

```powershell
$dist = Join-Path $env:TEMP "Nenkorori-$([guid]::NewGuid())"
./Tools~/Build-Package.ps1 -AuthorEmail 'test@example.invalid' -OutputDirectory $dist
./Tools~/Test-Package.ps1 -Directory $dist
```

- パッケージ ID、版、依存範囲、作者名はルートの `package.json` で管理する。ビルドは Git 管理下の配布対象ファイルを作業ツリーから読み込む。新しいファイルと Unity の `.meta` は事前に Git に追加する。
- 2回目以降の配布物をローカルで作る場合は `-PreviousListing <前回のindex.json>` も指定する。古い版の URL とチェックサムが残り、同じ版の再登録とダウングレードを拒否する。
- ZIP 直下の `package.json` にバージョン固有の URL とメールアドレスが入る。リストの同じ版にはさらに `zipSHA256` が入る。[VPM パッケージ仕様](https://vcc.docs.vrchat.com/vpm/packages/) と [リストの形式](https://vcc.docs.vrchat.com/vpm/repos/) を参照。

## 依存バージョン別の EditMode テスト

Unity 2022.3.22f1、vrc-get、各依存パッケージの配布元が必要。購入者向けの初回導入と配布元の登録を済ませる。ローカルキャッシュを使う場合は `-Offline` を付ける。初回は Unity Package Manager による Unity 標準パッケージの取得も必要になる。

```powershell
$work = Join-Path $env:TEMP "Nenkorori-tests-$([guid]::NewGuid())"
./Tools~/Test-Unity.ps1 -Directory $dist -Workspace $work -Unity 'C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe'
```

テストは新しい作業フォルダーに次の2プロジェクトを生成する。どちらも同じ ZIP を展開し、`manifest.json` の `testables` からテストを有効にする。

| 構成 | 依存の決め方 |
| --- | --- |
| Minimum | `vpmDependencies` の各下限と、対応する VRChat Base をテスト用プロジェクトに固定 |
| Resolved | 登録済みの配布元と現在の範囲指定から vrc-get で解決 |

解決後にインストールされた版を照合し、競合、範囲外、テストの欠落、失敗、スキップがあれば停止する。各構成の `*-versions.json`、解決ログ、Unity ログ、結果 XML を作業フォルダーに残す。作業フォルダーは依存製品の素材を含むので非公開で扱う。

ポーズシステムのマイナー版の上限を緩める場合は、可愛いポーズと一緒に更新した構成で確認する。特に16枠の補正クリップ、4つのロック、呼吸の切り替え、同期量を確認する。最後に手元のアバターで README の実機確認を行う。

## GitHub Releases と Aklva VPM への公開

1. `package.json` の版を決め、変更をコミットする。Pull Request と main への push で ZIP とリストを検証する。作者のメール欄はリポジトリ所有者の GitHub noreply アドレスを使う。公開用の連絡先を別に用意する場合は Actions 変数 `VPM_AUTHOR_EMAIL` を設定する。
2. 配布前に成果物を確認する場合は、Actions の **VPM package** を手動実行する。既存の安定版があれば最新の `index.json` から履歴を引き継ぐ。成果物を展開して上記の `-Directory` に指定できる。手動実行では公開しない。
3. 検証済みのコミットを main に push し、`v<version>` のタグを作成して push する。新規タグと `package.json` の版が一致すると、検証済みの ZIP と単体リストを GitHub Releases に公開する。
4. [Aklva VPM の Build Repo Listing](https://github.com/Aklva/vpm/actions/workflows/build-listing.yml) を main で実行し、`https://aklva.github.io/vpm/index.json` で新しい版と ZIP のハッシュを確認する。
5. 新規プロジェクトへの導入と既存プロジェクトの複製での更新を確認する。旧 ID が残っていないこと、共有プリセットと Prefab の参照、アンインストール後の状態も確認する。
