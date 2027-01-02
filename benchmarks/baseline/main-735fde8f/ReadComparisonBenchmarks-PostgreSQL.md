```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method          | StorageMode | SubjectId            | Mean         | Error        | StdDev       | Median       | Gen0    | Gen1   | Allocated |
|---------------- |------------ |--------------------- |-------------:|-------------:|-------------:|-------------:|--------:|-------:|----------:|
| **GetByKeyHit**     | **TempFile**    | **adonet**               | **163,602.3 ns** |  **2,015.07 ns** |  **1,682.67 ns** | **163,878.8 ns** |  **0.4883** |      **-** |    **1868 B** |
| GetByKeyMiss    | TempFile    | adonet               | 157,574.4 ns |  3,023.21 ns |  2,969.20 ns | 156,516.1 ns |  0.4883 |      - |    1734 B |
| List100         | TempFile    | adonet               | 259,641.8 ns |  5,348.64 ns | 15,686.62 ns | 258,694.7 ns |  4.8828 |      - |   15584 B |
| Projection      | TempFile    | adonet               | 353,031.1 ns |  6,962.97 ns | 14,223.51 ns | 352,945.8 ns |  6.8359 |      - |   21929 B |
| FilterOrderPage | TempFile    | adonet               | 249,257.9 ns |  4,923.60 ns | 11,508.76 ns | 249,099.5 ns |  1.4648 |      - |    5504 B |
| **GetByKeyHit**     | **TempFile**    | **dapper**               | **167,335.3 ns** |  **3,149.20 ns** |  **2,945.76 ns** | **166,849.1 ns** |  **0.4883** |      **-** |    **2124 B** |
| GetByKeyMiss    | TempFile    | dapper               | 163,777.5 ns |  2,781.53 ns |  3,311.21 ns | 163,143.3 ns |  0.4883 |      - |    1907 B |
| List100         | TempFile    | dapper               | 275,006.4 ns |  5,475.63 ns | 14,134.34 ns | 273,521.3 ns |  6.8359 |      - |   24481 B |
| Projection      | TempFile    | dapper               | 425,757.4 ns | 10,816.61 ns | 31,893.01 ns | 435,453.7 ns |  9.7656 |      - |   31841 B |
| FilterOrderPage | TempFile    | dapper               | 264,228.3 ns |  5,261.24 ns | 14,224.08 ns | 264,583.3 ns |  1.9531 |      - |    7608 B |
| **GetByKeyHit**     | **TempFile**    | **efcore-long-tracked**  |     **165.8 ns** |      **0.86 ns** |      **0.67 ns** |     **166.0 ns** |  **0.0637** |      **-** |     **200 B** |
| GetByKeyMiss    | TempFile    | efcore-long-tracked  | 290,702.4 ns |  5,784.64 ns | 16,874.07 ns | 290,026.5 ns |  2.9297 |      - |    9692 B |
| List100         | TempFile    | efcore-long-tracked  | 373,296.1 ns |  7,365.59 ns | 14,013.80 ns | 374,216.5 ns | 12.6953 |      - |   40129 B |
| Projection      | TempFile    | efcore-long-tracked  | 547,158.5 ns |  9,464.94 ns |  9,295.84 ns | 546,762.9 ns | 21.4844 |      - |   70309 B |
| FilterOrderPage | TempFile    | efcore-long-tracked  | 396,576.9 ns |  7,821.57 ns | 15,977.40 ns | 398,160.5 ns |  6.8359 |      - |   23413 B |
| **GetByKeyHit**     | **TempFile**    | **efcor(...)cking [23]** | **375,309.4 ns** |  **7,410.85 ns** | **18,728.16 ns** | **374,741.4 ns** | **12.6953** |      **-** |   **41841 B** |
| GetByKeyMiss    | TempFile    | efcor(...)cking [23] | 361,794.2 ns |  7,194.35 ns | 18,570.93 ns | 362,884.2 ns | 12.6953 |      - |   41502 B |
| List100         | TempFile    | efcor(...)cking [23] | 522,439.5 ns | 10,333.04 ns | 19,152.95 ns | 522,895.5 ns | 27.3438 |      - |   86380 B |
| Projection      | TempFile    | efcor(...)cking [23] | 638,304.0 ns | 11,815.98 ns | 18,741.40 ns | 637,762.8 ns | 31.2500 |      - |  103642 B |
| FilterOrderPage | TempFile    | efcor(...)cking [23] | 556,093.3 ns | 10,940.98 ns | 17,976.35 ns | 555,903.5 ns | 17.5781 |      - |   60666 B |
| **GetByKeyHit**     | **TempFile**    | **efcore-short-tracked** | **438,254.1 ns** |  **8,739.46 ns** | **17,045.65 ns** | **436,923.9 ns** | **13.6719** |      **-** |   **45307 B** |
| GetByKeyMiss    | TempFile    | efcore-short-tracked | 411,960.9 ns |  8,182.65 ns | 13,213.46 ns | 412,482.8 ns | 13.6719 |      - |   43501 B |
| List100         | TempFile    | efcore-short-tracked | 746,286.5 ns |  6,832.98 ns |  6,057.26 ns | 744,822.3 ns | 54.6875 |      - |  174776 B |
| Projection      | TempFile    | efcore-short-tracked | 647,357.5 ns | 12,639.83 ns | 20,767.60 ns | 644,601.9 ns | 31.2500 |      - |  103642 B |
| FilterOrderPage | TempFile    | efcore-short-tracked | 589,557.6 ns | 11,446.85 ns | 14,884.14 ns | 589,415.0 ns | 23.4375 |      - |   77308 B |
| **GetByKeyHit**     | **TempFile**    | **freesql**              | **237,757.7 ns** |  **4,730.66 ns** |  **9,447.64 ns** | **235,774.5 ns** |  **2.9297** | **2.4414** |   **10008 B** |
| GetByKeyMiss    | TempFile    | freesql              | 229,236.1 ns |  4,512.68 ns |  8,021.29 ns | 229,089.2 ns |  2.9297 | 2.4414 |    9851 B |
| List100         | TempFile    | freesql              | 351,987.2 ns |  6,925.98 ns | 15,202.69 ns | 353,266.7 ns |  9.7656 |      - |   32432 B |
| Projection      | TempFile    | freesql              | 767,981.4 ns |  5,283.73 ns |  4,683.88 ns | 769,035.8 ns | 42.9688 |      - |  138977 B |
| FilterOrderPage | TempFile    | freesql              | 426,177.3 ns |  8,291.68 ns | 13,853.53 ns | 426,814.4 ns |  7.8125 | 1.9531 |   25100 B |
| **GetByKeyHit**     | **TempFile**    | **freli(...)acked [23]** |     **396.8 ns** |      **1.36 ns** |      **1.20 ns** |     **396.5 ns** |  **0.0663** |      **-** |     **208 B** |
| GetByKeyMiss    | TempFile    | freli(...)acked [23] | 136,556.3 ns |  2,673.31 ns |  3,568.79 ns | 135,372.4 ns |  0.7324 |      - |    2595 B |
| List100         | TempFile    | freli(...)acked [23] | 319,448.3 ns |  6,337.03 ns | 17,873.71 ns | 324,925.9 ns | 11.7188 |      - |   38085 B |
| Projection      | TempFile    | freli(...)acked [23] | 407,388.3 ns |  6,086.97 ns |  5,082.90 ns | 407,756.7 ns | 10.7422 |      - |   36328 B |
| FilterOrderPage | TempFile    | freli(...)acked [23] | 311,149.1 ns |  7,244.56 ns | 21,132.71 ns | 312,916.7 ns |  5.8594 |      - |   19347 B |
| **GetByKeyHit**     | **TempFile**    | **freli(...)donly [25]** | **200,813.8 ns** |  **3,833.99 ns** |  **3,765.49 ns** | **201,385.6 ns** |  **2.9297** |      **-** |   **10073 B** |
| GetByKeyMiss    | TempFile    | freli(...)donly [25] | 196,253.8 ns |  3,866.61 ns |  6,565.80 ns | 196,311.8 ns |  2.9297 |      - |    9256 B |
| List100         | TempFile    | freli(...)donly [25] | 411,495.2 ns |  8,219.93 ns | 15,639.27 ns | 411,826.8 ns | 21.4844 |      - |   73056 B |
| Projection      | TempFile    | freli(...)donly [25] | 438,749.1 ns |  8,530.05 ns | 14,939.70 ns | 442,198.0 ns | 12.6953 |      - |   40456 B |
| FilterOrderPage | TempFile    | freli(...)donly [25] | 369,331.4 ns |  7,347.81 ns | 15,174.50 ns | 370,378.0 ns |  8.7891 |      - |   29990 B |
| **GetByKeyHit**     | **TempFile**    | **freli(...)acked [24]** | **175,565.5 ns** |  **1,907.51 ns** |  **1,489.26 ns** | **175,416.1 ns** |  **1.9531** |      **-** |    **7322 B** |
| GetByKeyMiss    | TempFile    | freli(...)acked [24] | 168,131.8 ns |  1,713.77 ns |  1,431.07 ns | 168,198.8 ns |  1.9531 |      - |    6566 B |
| List100         | TempFile    | freli(...)acked [24] | 418,239.1 ns |  8,267.72 ns | 15,929.09 ns | 419,964.0 ns | 19.5313 |      - |   65168 B |
| Projection      | TempFile    | freli(...)acked [24] | 429,489.5 ns |  8,541.42 ns | 15,401.95 ns | 432,401.2 ns | 12.6953 |      - |   40289 B |
| FilterOrderPage | TempFile    | freli(...)acked [24] | 360,314.6 ns |  7,205.83 ns | 19,108.84 ns | 360,555.3 ns |  8.7891 |      - |   28063 B |
| **GetByKeyHit**     | **TempFile**    | **linq2db**              | **243,718.7 ns** |  **4,852.75 ns** | **10,446.06 ns** | **242,551.6 ns** |  **4.8828** |      **-** |   **17205 B** |
| GetByKeyMiss    | TempFile    | linq2db              | 231,794.8 ns |  4,504.20 ns |  5,531.56 ns | 231,631.4 ns |  4.8828 |      - |   16983 B |
| List100         | TempFile    | linq2db              | 333,357.7 ns |  6,627.54 ns | 12,769.02 ns | 331,019.4 ns |  9.7656 |      - |   30656 B |
| Projection      | TempFile    | linq2db              | 512,573.7 ns |  9,938.83 ns |  8,810.51 ns | 512,594.7 ns | 13.6719 |      - |   45714 B |
| FilterOrderPage | TempFile    | linq2db              | 437,596.3 ns |  8,479.45 ns | 13,201.49 ns | 437,706.1 ns | 14.6484 |      - |   47513 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)acked [23]** |     **433.7 ns** |      **2.93 ns** |      **2.60 ns** |     **433.1 ns** |  **0.0892** |      **-** |     **280 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)acked [23] | 188,129.5 ns |  3,100.38 ns |  3,317.37 ns | 187,881.6 ns |  3.9063 |      - |   12895 B |
| List100         | TempFile    | nhibe(...)acked [23] | 388,003.7 ns |  7,721.27 ns | 15,597.35 ns | 388,974.1 ns | 13.6719 |      - |   45104 B |
| Projection      | TempFile    | nhibe(...)acked [23] | 573,945.1 ns | 10,563.88 ns | 15,811.52 ns | 573,531.7 ns | 25.3906 |      - |   81993 B |
| FilterOrderPage | TempFile    | nhibe(...)acked [23] | 445,574.5 ns |  8,156.38 ns |  6,810.94 ns | 445,495.3 ns | 15.6250 |      - |   49352 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)eless [26]** | **202,210.4 ns** |  **3,678.22 ns** |  **4,910.32 ns** | **201,018.4 ns** |  **6.3477** |      **-** |   **21218 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)eless [26] | 191,655.7 ns |  3,458.94 ns |  3,235.49 ns | 192,429.0 ns |  5.3711 |      - |   18305 B |
| List100         | TempFile    | nhibe(...)eless [26] | 705,403.1 ns |  6,672.46 ns |  5,571.80 ns | 704,591.9 ns | 62.5000 |      - |  197521 B |
| Projection      | TempFile    | nhibe(...)eless [26] | 585,402.8 ns | 11,292.08 ns | 14,280.86 ns | 585,588.2 ns | 27.3438 |      - |   87675 B |
| FilterOrderPage | TempFile    | nhibe(...)eless [26] | 535,532.7 ns | 10,554.22 ns | 15,797.05 ns | 537,000.0 ns | 25.3906 |      - |   83481 B |
| **GetByKeyHit**     | **TempFile**    | **nhibe(...)acked [24]** | **208,065.8 ns** |  **3,787.62 ns** |  **7,297.45 ns** | **207,203.7 ns** |  **7.3242** |      **-** |   **22986 B** |
| GetByKeyMiss    | TempFile    | nhibe(...)acked [24] | 192,750.0 ns |  3,792.83 ns |  4,515.10 ns | 192,469.0 ns |  6.3477 |      - |   20075 B |
| List100         | TempFile    | nhibe(...)acked [24] | 712,267.1 ns |  5,373.54 ns |  5,026.41 ns | 711,961.9 ns | 62.5000 | 1.9531 |  199183 B |
| Projection      | TempFile    | nhibe(...)acked [24] | 591,055.2 ns | 11,794.66 ns | 17,288.47 ns | 587,738.7 ns | 27.3438 |      - |   89180 B |
| FilterOrderPage | TempFile    | nhibe(...)acked [24] | 519,434.6 ns | 10,264.07 ns | 14,388.79 ns | 520,492.8 ns | 25.3906 |      - |   85136 B |
| **GetByKeyHit**     | **TempFile**    | **npoco**                | **230,619.6 ns** |  **4,566.60 ns** |  **9,927.42 ns** | **229,359.6 ns** | **15.6250** |      **-** |   **51799 B** |
| GetByKeyMiss    | TempFile    | npoco                | 224,032.9 ns |  4,418.16 ns | 10,062.38 ns | 223,532.9 ns | 15.6250 |      - |   51312 B |
| List100         | TempFile    | npoco                | 359,411.3 ns |  7,137.00 ns | 16,961.85 ns | 360,034.7 ns | 21.4844 |      - |   69511 B |
| Projection      | TempFile    | npoco                | 453,396.1 ns |  8,939.73 ns | 14,688.23 ns | 455,243.4 ns | 17.5781 |      - |   58518 B |
| FilterOrderPage | TempFile    | npoco                | 336,069.4 ns |  6,714.53 ns | 18,380.92 ns | 336,036.2 ns | 13.6719 |      - |   43360 B |
| **GetByKeyHit**     | **TempFile**    | **repodb**               | **175,452.4 ns** |  **3,133.76 ns** |  **2,931.32 ns** | **176,387.0 ns** |  **0.9766** |      **-** |    **4178 B** |
| GetByKeyMiss    | TempFile    | repodb               | 169,929.6 ns |  2,519.35 ns |  2,233.34 ns | 170,848.7 ns |  0.9766 |      - |    3809 B |
| List100         | TempFile    | repodb               | 323,528.3 ns |  7,102.80 ns | 20,831.28 ns | 322,286.1 ns |  7.8125 |      - |   26295 B |
| Projection      | TempFile    | repodb               | 420,687.2 ns |  8,393.00 ns | 20,588.18 ns | 418,342.4 ns |  9.7656 |      - |   33509 B |
| FilterOrderPage | TempFile    | repodb               | 275,074.9 ns |  5,463.10 ns | 15,586.52 ns | 272,654.0 ns |  1.9531 |      - |    8368 B |
| **GetByKeyHit**     | **TempFile**    | **sqlsugar**             | **283,651.0 ns** |  **6,561.52 ns** | **19,243.79 ns** | **282,876.0 ns** |  **5.8594** |      **-** |   **21359 B** |
| GetByKeyMiss    | TempFile    | sqlsugar             | 267,964.8 ns |  5,339.73 ns | 13,878.67 ns | 267,859.9 ns |  6.3477 |      - |   21393 B |
| List100         | TempFile    | sqlsugar             | 459,358.9 ns |  8,115.24 ns |  9,660.61 ns | 458,473.7 ns | 16.6016 |      - |   52124 B |
| Projection      | TempFile    | sqlsugar             | 685,387.2 ns |  9,125.51 ns |  8,089.52 ns | 684,553.2 ns | 17.5781 |      - |   57135 B |
| FilterOrderPage | TempFile    | sqlsugar             | 538,334.4 ns | 10,557.19 ns | 15,140.81 ns | 534,948.0 ns | 17.5781 |      - |   55841 B |
