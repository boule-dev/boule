# Boule 示範：給 Rubist

約 8 分鐘，七個步驟。只有 5 分鐘時跳過第 2、4 步，第 7 步也會講到沒有 GVL。
主軸是「**這就是 Ruby，只是跑在 .NET 上，所以多了一些 CRuby 做不到的事**」。

```sh
demo/run.sh                                         # 依序執行，每步之間按 Enter
demo/run.sh 3                                       # 只跑一步
RUBY="/path/to/ruby-4.0 --yjit" demo/run.sh         # 第 1、3、4、7 步同時用 CRuby 跑一次來對照
```

第一次會先建置並安裝第 5 到 7 步的 gem，需要網路、.NET 11 SDK、C 編譯器和 curl，但不需要 CRuby。第 6 步還需要 Linux（glibc 2.38 以上，例如 Ubuntu 24.04、Debian 13）、`clang`、`make` 和 `xz`；少了任何一樣，`run.sh` 會說明並跳過這一步，所以在 Mac 上會跳過。`run.sh` 會看作業系統和 CPU：Mac、x64 和有 LSE 指令的 arm64 用預先編譯的版本；沒有 LSE 的 arm64（例如 Raspberry Pi 4）用一般建置，啟動會慢一點。
Linux 和 macOS 都能跑。除非另外註明，下面的數字都是在 x64、4 核心的機器上量的。七步在 Linux arm64 實機上也都跑過，Mac（M1 Max）上則是第 6 步以外都跑過。在 Linux arm64 上，第一次執行含建置約 2 分鐘。第 5 步第一次也要另外建置約 40 秒，所以上台前請在要用的機器上整個跑一次，之後就不需要網路了。

Mac 上如果有 LuLu 之類的防火牆，要先放行：第一次建置時 `dotnet` 會連 nuget.org，安裝第 5、7 步的 gem 時 `boule` 會連 rubygems.org。

第 7 步會開 http://localhost:4567 。在 Docker 裡跑的話，容器要用 `-p 4567:4567 -p 4568:4568` 啟動（4568 是 CRuby 的對照版）。其他容器環境偵測不到時，加上 `HOST=0.0.0.0`。

## 講解順序

### 開場（30 秒）

> Boule 把 Ruby 4.0 編譯成 .NET 的 IL，再由 .NET 執行。.NET 是微軟的開源平台，C# 就跑在上面，角色類似 JRuby 的 JVM。

### 1. 這就是 Ruby（60 秒）`1_just_ruby.rb`

- 先看程式：樣式比對、refinement、用 `method_missing` 和 `instance_eval` 寫的 HTML builder、無限的 lazy Enumerator。
- 重點：這個檔案完全沒有提到 .NET，CRuby 4.0 印出的結果一模一樣。
- 數字：ruby/spec 的 `language` 通過 2687 / 2692，也就是 99.8%（數字來自 docs/status.md）。

### 2. 不用裝 gem 就有 .NET（75 秒）`2_dotnet.rb`

- `JsonNode.parse` 是 .NET 的 JSON 解析器。它回傳的物件**就是** Array 和 Hash，`map`、`sum` 直接能用。
- .NET 的 class 也是開放的，可以重新打開加上 `to_i`。
- C# 的擴充方法很像 refinement，所以用同一個關鍵字 `using` 啟用。`order_by_descending { }.then_by { }` 可以讓字串遞減排序，再接第二個條件，`sort_by` 很難寫出來。
- 給 .NET 的人：這是 LINQ，block 會變成 delegate。

### 3. 十萬個 Fiber（45 秒）`3_fibers.rb`

- 十萬個 Fiber 同時活著，約 0.2 秒、190 MB，整個程式只有 10 條左右的作業系統執行緒。arm64 實機約 0.4 秒、205 MB。
- 同一台 Linux 上，CRuby 會停在 `can't allocate fiber stack`，因為它的每個 Fiber 都要一塊自己的 stack，而系統預設限制了記憶體區塊的數量。這個限制可以調高，也因系統而異，所以請說「預設設定下」。
- 給 .NET 的人：Fiber 建立在 .NET 11 的 runtime-async 上。

### 4. 沒有 GVL（60 秒）`4_threads.rb`

- 純 Ruby 的 Mandelbrot，同樣的工作分給 1 條和 4 條 Thread。
- 4 核心的機器上，Boule 快了 2.5 到 3 倍，CRuby 沒有變快。設了 `RUBY` 時，CRuby 這一步要跑半分鐘以上。
- 只比較「1 條和 4 條」。不要拿這個例子說 Boule 整體比 CRuby 快：浮點數迴圈剛好是 Boule 的強項，20 個測試平均起來約是 YJIT 的 0.9 倍（數字來自 docs/status.md，這次沒有重測）。

### 5. 讓 C# 用你寫的 Ruby，連 gem 一起（75 秒）`5_library`

- 先看 `Jewels/jewels.rb`：普通的 Ruby module，用了 Gemfile 裡的 `kramdown`，再加上 RBS 註解。再看 `App/Program.cs`：C# 像引用一般專案一樣呼叫它。
- `tidy!` 裡的 `reject!`、`map!`、`<<` 直接改到 C# 的 `List`，沒有複製。
- 印出來的 HTML 是 `kramdown` 產生的。gem 包在 `Jewels.dll` 裡，執行的機器不用裝 Ruby，也不用裝 gem。
- 現場效果：拿掉最後一行 `Jewels.Precious(42);` 的註解再跑一次，C# 編譯器會依照 RBS 報錯：`cannot convert from 'int' to 'string'`。

### 6. C extension 也能跑（60 秒）`6_c_extensions`

- 先看 `Gemfile`：`nokogiri` 和 `bcrypt`，都是用 C 寫的 gem。`boule bundle install` 會把它們的 C 程式碼，連同 nokogiri 附的 libxml2，編譯成 .NET 的程式碼。
- 執行 `app.rb`：libxml2 修好沒關的 HTML 標籤，CSS 和 XPath 都能用，bcrypt 也能驗證密碼。
- 最後兩行的 `nokogiri.so.dll` 和 `bcrypt_ext.so.dll` 就是重點：原本的 `.so` 變成了 .NET 的 DLL。
- 安裝約 1 分鐘，請事先跑過，不要在台上等。
- 給 .NET 的人：C 是先由 clang 編譯，再用 [Rilica](https://github.com/mayuki/Rilica) 轉成 IL。

### 7. 壓軸：Sinatra（75 秒）`7_sinatra`

- 先看 `Gemfile` 和 `app.rb`：就是一般的 Sinatra 程式。gem 是用 `boule bundle install` 從 rubygems.org 裝的，跑的是 CRuby 原本的 Bundler。
- 打開 http://localhost:4567 。瀏覽器會同時要好幾張圖磚，每個請求是一條 Thread，全部用純 Ruby 計算，所以能看到圖磚一起長出來。
- 重新整理幾次，頁面下方的秒數會從約 3 秒降到約 1 秒，因為 .NET 會把常跑的程式碼再最佳化。
- 想對照的話：設了 `RUBY` 時，同一個 `app.rb` 會同時用 CRuby 開在 http://localhost:4568 ，標題會寫 `on ruby`。兩頁要一前一後打開，不要同時，否則會互搶 CPU。同樣的計算，CRuby 加 YJIT 約 14 秒，不加約 29 秒（x64、4 核心）。這也是浮點數迴圈，和第 4 步一樣，不要說成整體比較快。改成用 block 數質數的請求，4 個同時送時和 CRuby 差不多，一個一個送時反而比較慢。
- 按 Ctrl-C 結束。

### 收尾（30 秒）

> 語法幾乎齊了，標準函式庫大多有了，連 nokogiri 這種有 C extension 的 gem 也開始能跑。它還是原型，歡迎拿你的 gem 來試。

## 有人想看別的時

用 irb 直接試，事先裝好：

```sh
boule=artifacts/demo-linux-x64/boule          # 目錄名稱依機器而定：demo-linux-arm64、demo-osx-arm64
$boule gem install irb rspec
$($boule gem env home)/bin/irb
```

RSpec 同樣在 `$($boule gem env home)/bin/rspec`，測試失敗時的報告也正常。

## 觀眾可能會問

| 問題 | 答案 |
|---|---|
| 能跑我的 gem 嗎？ | 很有機會。沒有 C extension 的 gem，Sinatra、RSpec、kramdown 都試過能跑。有 C extension 的，`racc`、`bcrypt`、`msgpack`、`nokogiri` 可以在 Linux 上編譯；用 C++ 寫的，或需要系統函式庫的（例如 `pg`）還不行。 |
| 那 Rails 呢？ | 還沒試過，不要承諾。 |
| 比 CRuby 快嗎？ | 看程式。整體接近 YJIT，數值迴圈較快，例外處理較慢。 |
| 沒有 GVL，Array 安全嗎？ | 變數、Array、Hash 和 String 的每個單一操作都是安全的，不加 Mutex 也不會壞掉。連續兩個操作還是要加鎖，和 CRuby 一樣。示範裡每條 Thread 只回傳自己的結果。 |
| 和 JRuby、IronRuby 差在哪？ | JRuby 在 JVM 上。IronRuby 也在 .NET 上，但停在 1.9 左右的 Ruby。Boule 的目標是 Ruby 4.0。 |

**現場改程式時請避開**，這些目前還沒有：`Ractor`、`TracePoint`、`fork`、`Fiber#transfer`。
