```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 0.80GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method          | StorageMode | SubjectId            | Mean         | Error        | StdDev       | Gen0    | Gen1   | Allocated |
|---------------- |------------ |--------------------- |-------------:|-------------:|-------------:|--------:|-------:|----------:|
| **GetByKeyHit**     | **TempFile**    | **adonet**               | **163,102.3 ns** |  **2,096.95 ns** |  **1,751.05 ns** |  **0.4883** |      **-** |    **1874 B** |
| GetByKeyMiss    | TempFile    | adonet               | 158,922.3 ns |  2,265.13 ns |  2,007.98 ns |  0.4883 |      - |    1732 B |
| List100         | TempFile    | adonet               | 272,658.2 ns |  5,451.58 ns | 12,305.13 ns |  4.8828 |      - |   15563 B |
| Projection      | TempFile    | adonet               | 368,714.7 ns |  7,282.53 ns | 15,831.63 ns |  6.8359 |      - |   21928 B |
| FilterOrderPage | TempFile    | adonet               | 262,290.5 ns |  5,224.31 ns | 12,108.13 ns |  1.4648 |      - |    5502 B |
| **GetByKeyHit**     | **TempFile**    | **dapper**               | **166,018.3 ns** |  **2,057.32 ns** |  **1,717.95 ns** |  **0.4883** |      **-** |    **2125 B** |
| GetByKeyMiss    | TempFile    | dapper               | 161,186.9 ns |  2,470.13 ns |  2,189.71 ns |  0.4883 |      - |    1916 B |
| List100         | TempFile    | dapper               | 290,309.3 ns |  5,794.28 ns | 13,770.72 ns |  6.8359 |      - |   24488 B |
| Projection      | TempFile    | dapper               | 399,538.3 ns |  7,988.27 ns |  9,199.30 ns |  9.7656 |      - |   31798 B |
| FilterOrderPage | TempFile    | dapper               | 270,157.7 ns |  5,366.48 ns |  8,032.30 ns |  1.9531 |      - |    7599 B |
| **GetByKeyHit**     | **TempFile**    | **efcore-long-tracked**  |     **159.9 ns** |      **1.18 ns** |      **1.05 ns** |  **0.0637** |      **-** |     **200 B** |
| GetByKeyMiss    | TempFile    | efcore-long-tracked  | 253,209.7 ns |  4,993.58 ns | 10,533.15 ns |  2.9297 |      - |    9693 B |
| List100         | TempFile    | efcore-long-tracked  | 350,533.4 ns |  6,794.80 ns |  7,270.36 ns | 12.6953 |      - |   40129 B |
| Projection      | TempFile    | efcore-long-tracked  | 519,420.3 ns |  9,207.38 ns | 12,603.16 ns | 21.4844 |      - |   70153 B |
| FilterOrderPage | TempFile    | efcore-long-tracked  | 408,881.4 ns |  7,947.69 ns | 15,121.31 ns |  6.8359 |      - |   23458 B |
| **GetByKeyHit**     | **TempFile**    | **efcor(...)cking [23]** | **390,272.6 ns** |  **7,771.91 ns** | **18,770.05 ns** | **12.6953** |      **-** |   **41920 B** |
| GetByKeyMiss    | TempFile    | efcor(...)cking [23] | 384,802.9 ns |  7,619.59 ns | 17,960.27 ns | 12.6953 |      - |   41443 B |
| List100         | TempFile    | efcor(...)cking [23] | 530,632.3 ns | 10,607.63 ns | 17,428.64 ns | 27.3438 |      - |   86377 B |
| Projection      | TempFile    | efcor(...)cking [23] | 652,205.4 ns | 13,008.03 ns | 14,980.07 ns | 31.2500 |      - |  103642 B |
| FilterOrderPage | TempFile    | efcor(...)cking [23] | 553,383.9 ns | 10,832.01 ns | 16,541.63 ns | 17.5781 |      - |   60626 B |
| **GetByKeyHit**     | **TempFile**    | **efcore-short-tracked** | **449,582.2 ns** |  **8,801.29 ns** | **16,530.95 ns** | **13.6719** |      **-** |   **45233 B** |
| GetByKeyMiss    | TempFile    | efcore-short-tracked | 419,682.1 ns |  8,262.07 ns | 11,582.26 ns | 13.6719 |      - |   43454 B |
| List100         | TempFile    | efcore-short-tracked | 703,587.1 ns | 13,664.70 ns | 23,932.61 ns | 54.6875 |      - |  174715 B |
| Projection      | TempFile    | efcore-short-tracked | 657,906.9 ns | 12,950.58 ns | 20,912.78 ns | 31.2500 |      - |  103576 B |
| FilterOrderPage | TempFile    | efcore-short-tracked | 606,896.5 ns | 11,814.33 ns | 15,771.80 ns | 23.4375 |      - |   77240 B |
| **GetByKeyHit**     | **TempFile**    | **frank(...)acked [23]** |     **396.9 ns** |      **1.15 ns** |      **0.96 ns** |  **0.0663** |      **-** |     **208 B** |
| GetByKeyMiss    | TempFile    | frank(...)acked [23] | 138,513.1 ns |  2,763.95 ns |  5,123.17 ns |  0.2441 |      - |     992 B |
| List100         | TempFile    | frank(...)acked [23] | 262,885.5 ns |  6,631.59 ns | 19,553.39 ns |  3.9063 |      - |   14049 B |
| Projection      | TempFile    | frank(...)acked [23] | 422,428.9 ns |  5,172.41 ns |  4,838.27 ns | 10.7422 |      - |   36496 B |
| FilterOrderPage | TempFile    | frank(...)acked [23] | 282,516.4 ns |  7,518.45 ns | 22,168.34 ns |  3.9063 |      - |   14338 B |
| **GetByKeyHit**     | **TempFile**    | **frank(...)donly [25]** | **210,191.7 ns** |  **4,090.52 ns** |  **5,460.73 ns** |  **2.9297** |      **-** |    **9783 B** |
| GetByKeyMiss    | TempFile    | frank(...)donly [25] | 204,066.7 ns |  2,313.82 ns |  2,051.14 ns |  2.9297 |      - |    9225 B |
| List100         | TempFile    | frank(...)donly [25] | 381,176.0 ns |  7,308.66 ns | 13,364.30 ns | 17.5781 |      - |   57132 B |
| Projection      | TempFile    | frank(...)donly [25] | 451,677.0 ns |  8,665.60 ns |  9,979.32 ns | 12.6953 |      - |   40215 B |
| FilterOrderPage | TempFile    | frank(...)donly [25] | 361,050.6 ns |  7,109.43 ns | 15,455.33 ns |  7.8125 |      - |   26283 B |
| **GetByKeyHit**     | **TempFile**    | **frank(...)acked [24]** | **172,475.5 ns** |  **2,656.58 ns** |  **2,218.36 ns** |  **1.4648** |      **-** |    **5529 B** |
| GetByKeyMiss    | TempFile    | frank(...)acked [24] | 166,058.8 ns |  2,836.24 ns |  3,786.29 ns |  1.4648 |      - |    4948 B |
| List100         | TempFile    | frank(...)acked [24] | 385,230.6 ns |  7,678.84 ns | 16,364.23 ns | 15.6250 |      - |   49259 B |
| Projection      | TempFile    | frank(...)acked [24] | 448,456.9 ns |  8,891.40 ns | 13,578.10 ns | 12.6953 |      - |   40216 B |
| FilterOrderPage | TempFile    | frank(...)acked [24] | 364,037.9 ns |  7,254.90 ns | 19,364.80 ns |  7.8125 |      - |   24819 B |
| **GetByKeyHit**     | **TempFile**    | **freesql**              | **249,189.8 ns** |  **4,851.57 ns** |  **8,105.88 ns** |  **2.9297** | **2.4414** |    **9995 B** |
| GetByKeyMiss    | TempFile    | freesql              | 244,370.3 ns |  4,867.61 ns |  9,378.24 ns |  2.9297 | 2.4414 |    9833 B |
| List100         | TempFile    | freesql              | 362,059.7 ns |  6,768.02 ns | 11,853.64 ns |  9.7656 |      - |   32408 B |
| Projection      | TempFile    | freesql              | 774,296.4 ns |  5,637.28 ns |  4,707.38 ns | 42.9688 |      - |  138911 B |
| FilterOrderPage | TempFile    | freesql              | 430,553.5 ns |  8,529.25 ns | 16,835.92 ns |  7.8125 | 1.9531 |   25045 B |
| **GetByKeyHit**     | **TempFile**    | **linq2db**              | **249,497.8 ns** |  **4,982.19 ns** | **10,936.03 ns** |  **4.8828** |      **-** |   **16708 B** |
| GetByKeyMiss    | TempFile    | linq2db              | 244,775.3 ns |  4,716.59 ns | 11,480.84 ns |  4.8828 |      - |   16951 B |
| List100         | TempFile    | linq2db              | 333,216.3 ns |  6,646.65 ns | 14,449.28 ns |  9.7656 |      - |   30624 B |
| Projection      | TempFile    | linq2db              | 518,280.6 ns | 10,153.30 ns | 16,395.69 ns | 13.6719 |      - |   45734 B |
| FilterOrderPage | TempFile    | linq2db              | 451,877.8 ns |  8,993.00 ns | 11,373.26 ns | 13.6719 |      - |   47952 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)acked [23]** |     **428.0 ns** |      **3.30 ns** |      **3.09 ns** |  **0.0892** |      **-** |     **280 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)acked [23] | 189,189.2 ns |  2,230.51 ns |  1,977.29 ns |  3.9063 |      - |   12879 B |
| List100         | TempFile    | nhibe(...)acked [23] | 384,987.9 ns |  7,596.67 ns | 15,857.09 ns | 13.6719 |      - |   45075 B |
| Projection      | TempFile    | nhibe(...)acked [23] | 578,048.3 ns | 11,045.96 ns | 13,969.61 ns | 25.3906 |      - |   81924 B |
| FilterOrderPage | TempFile    | nhibe(...)acked [23] | 455,381.2 ns |  9,033.16 ns | 14,327.55 ns | 14.6484 |      - |   48849 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)eless [26]** | **209,991.0 ns** |  **4,151.67 ns** |  **7,486.32 ns** |  **6.3477** |      **-** |   **21202 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)eless [26] | 197,430.6 ns |  3,531.25 ns |  3,303.13 ns |  5.3711 |      - |   18264 B |
| List100         | TempFile    | nhibe(...)eless [26] | 709,504.2 ns |  9,667.91 ns |  8,570.35 ns | 62.5000 |      - |  197455 B |
| Projection      | TempFile    | nhibe(...)eless [26] | 586,452.5 ns | 11,286.01 ns | 11,084.37 ns | 27.3438 |      - |   87570 B |
| FilterOrderPage | TempFile    | nhibe(...)eless [26] | 526,667.7 ns | 10,341.88 ns | 19,925.30 ns | 25.3906 |      - |   83413 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)acked [24]** | **215,306.3 ns** |  **4,191.45 ns** |  **6,143.78 ns** |  **6.8359** |      **-** |   **22968 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)acked [24] | 200,452.5 ns |  3,921.32 ns |  4,959.22 ns |  6.3477 |      - |   20052 B |
| List100         | TempFile    | nhibe(...)acked [24] | 719,178.6 ns |  9,857.02 ns |  8,737.99 ns | 62.5000 | 1.9531 |  199117 B |
| Projection      | TempFile    | nhibe(...)acked [24] | 597,829.1 ns | 11,748.26 ns | 18,971.24 ns | 27.3438 |      - |   89112 B |
| FilterOrderPage | TempFile    | nhibe(...)acked [24] | 537,374.3 ns | 10,516.74 ns | 11,252.79 ns | 25.3906 |      - |   85070 B |
| **GetByKeyHit**     | **TempFile**    | **npoco**                | **244,105.2 ns** |  **4,792.09 ns** |  **9,346.61 ns** | **15.6250** |      **-** |   **51757 B** |
| GetByKeyMiss    | TempFile    | npoco                | 235,455.7 ns |  4,677.14 ns | 10,266.44 ns | 15.6250 |      - |   51274 B |
| List100         | TempFile    | npoco                | 370,686.3 ns |  7,314.19 ns | 17,941.84 ns | 21.4844 |      - |   69464 B |
| Projection      | TempFile    | npoco                | 460,291.1 ns |  9,134.65 ns | 10,153.14 ns | 17.5781 |      - |   58444 B |
| FilterOrderPage | TempFile    | npoco                | 349,955.5 ns |  6,895.06 ns | 14,693.94 ns | 13.6719 |      - |   43323 B |
| **GetByKeyHit**     | **TempFile**    | **repodb**               | **177,038.5 ns** |  **2,325.64 ns** |  **1,942.02 ns** |  **0.9766** |      **-** |    **4143 B** |
| GetByKeyMiss    | TempFile    | repodb               | 172,686.2 ns |  2,134.56 ns |  1,782.45 ns |  0.9766 |      - |    3822 B |
| List100         | TempFile    | repodb               | 325,805.2 ns |  6,477.51 ns | 17,401.41 ns |  7.8125 |      - |   26273 B |
| Projection      | TempFile    | repodb               | 443,570.1 ns |  8,759.94 ns | 17,695.51 ns |  9.7656 |      - |   33442 B |
| FilterOrderPage | TempFile    | repodb               | 286,997.0 ns |  5,703.01 ns | 15,024.01 ns |  1.9531 |      - |    8336 B |
| **GetByKeyHit**     | **TempFile**    | **sqlsugar**             | **291,533.2 ns** |  **5,788.62 ns** | **13,530.72 ns** |  **5.8594** |      **-** |   **21415 B** |
| GetByKeyMiss    | TempFile    | sqlsugar             | 278,781.1 ns |  5,473.07 ns | 11,180.04 ns |  6.3477 |      - |   21176 B |
| List100         | TempFile    | sqlsugar             | 463,418.0 ns |  7,704.60 ns |  6,433.69 ns | 16.6016 |      - |   52086 B |
| Projection      | TempFile    | sqlsugar             | 643,105.7 ns | 12,793.29 ns | 13,137.77 ns | 17.5781 |      - |   56950 B |
| FilterOrderPage | TempFile    | sqlsugar             | 548,730.6 ns | 10,957.16 ns | 11,252.20 ns | 17.5781 |      - |   55810 B |
