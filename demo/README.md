# Boule 示範：給 Rubist

約 5 分鐘，五個步驟。主軸是「**這就是 Ruby，只是跑在 .NET 上，所以多了一些 CRuby 做不到的事**」。

```sh
demo/run.sh                                         # 依序執行，每步之間按 Enter
demo/run.sh 3                                       # 只跑一步
RUBY="/path/to/ruby-4.0 --yjit" demo/run.sh         # 第 1、3、4 步同時用 CRuby 跑一次來對照
```

第一次會先建置，需要 .NET 11 SDK、C 編譯器和 curl。`run.sh` 會看 CPU：x64 和有 LSE 指令的 arm64 用預先編譯的版本；沒有 LSE 的 arm64（例如 Raspberry Pi 4）用一般建置，啟動會慢一點。
只能在 Linux 上跑，第 3 步會讀 `/proc`。下面的數字都是在 x64 上量的，arm64 只在模擬器上試過，所以上台前請在要用的機器上整個跑一次。

## 講解順序

### 開場（30 秒）

> Boule 把 Ruby 4.0 編譯成 .NET 的 IL，再由 .NET 執行。.NET 是微軟的開源平台，C# 就跑在上面，角色類似 JRuby 的 JVM。

### 1. 這就是 Ruby（60 秒）`1_just_ruby.rb`

- 先看程式：樣式比對、refinement、用 `method_missing` 和 `instance_eval` 寫的 HTML builder、無限的 lazy Enumerator。
- 重點：這個檔案完全沒有提到 .NET，CRuby 4.0 印出的結果一模一樣。
- 數字：ruby/spec 的 `language` 通過 2676 / 2692，也就是 99.4%。

### 2. 不用裝 gem 就有 .NET（75 秒）`2_dotnet.rb`

- `JsonNode.parse` 是 .NET 的 JSON 解析器。它回傳的物件**就是** Array 和 Hash，`map`、`sum` 直接能用。
- .NET 的 class 也是開放的，可以重新打開加上 `to_i`。
- C# 的擴充方法很像 refinement，所以用同一個關鍵字 `using` 啟用。`order_by_descending { }.then_by { }` 可以讓字串遞減排序，再接第二個條件，`sort_by` 很難寫出來。
- 給 .NET 的人：這是 LINQ，block 會變成 delegate。

### 3. 十萬個 Fiber（45 秒）`3_fibers.rb`

- 十萬個 Fiber 同時活著，約 0.15 秒、165 MB，整個程式只有 9 條作業系統執行緒。
- 同一台 Linux 上，CRuby 會停在 `can't allocate fiber stack`，因為它的每個 Fiber 都要一塊自己的 stack，而系統預設限制了記憶體區塊的數量。這個限制可以調高，也因系統而異，所以請說「預設設定下」。
- 給 .NET 的人：Fiber 建立在 .NET 11 的 runtime-async 上。

### 4. 沒有 GVL（60 秒）`4_threads.rb`

- 純 Ruby 的 Mandelbrot，同樣的工作分給 1 條和 4 條 Thread。
- 4 核心的機器上，Boule 快了 2.6 到 3.4 倍，CRuby 沒有變快。
- 只比較「1 條和 4 條」。不要拿這個例子說 Boule 整體比 CRuby 快：浮點數迴圈剛好是 Boule 的強項，20 個測試平均起來約是 YJIT 的 0.9 倍（數字來自 docs/status.md，這次沒有重測）。

### 5. 讓 C# 用你寫的 Ruby（60 秒）`5_library`

- 先看 `Gems/gems.rb`：普通的 Ruby module，加上 RBS 註解。再看 `App/Program.cs`：C# 像引用一般專案一樣呼叫它。
- `tidy!` 裡的 `reject!`、`map!`、`<<` 直接改到 C# 的 `List`，沒有複製。
- 現場效果：拿掉最後一行 `Gems.Precious(42);` 的註解再跑一次，C# 編譯器會依照 RBS 報錯：`cannot convert from 'int' to 'string'`。

### 收尾（30 秒）

> 語法幾乎齊了，核心類別和標準函式庫還在補。現在是能跑的原型，還不能直接搬現有的 Ruby 專案過來。

## 觀眾可能會問

| 問題 | 答案 |
|---|---|
| 能跑 Rails 或我的 gem 嗎？ | 還不行。沒有 RubyGems，也沒有 C extension。`require "json"` 和 `require "date"` 會是 LoadError。 |
| 比 CRuby 快嗎？ | 看程式。整體接近 YJIT，數值迴圈較快，例外處理較慢。 |
| 沒有 GVL，Array 安全嗎？ | 變數、Array 和 Hash 不加 Mutex 也不會壞掉，但多條 Thread 同時改同一個 String 仍可能掉字。示範裡每條 Thread 只回傳自己的結果。 |
| 和 JRuby、IronRuby 差在哪？ | JRuby 在 JVM 上。IronRuby 也在 .NET 上，但停在 1.9 左右的 Ruby。Boule 的目標是 Ruby 4.0。 |

**現場改程式時請避開**，這些目前還沒有：`Data.define`、`Enumerator.produce`、`system`、`Ractor`。
