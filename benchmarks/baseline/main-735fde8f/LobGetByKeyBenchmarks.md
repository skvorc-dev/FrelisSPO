```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method      | Mode    | Provider | Mean      | Error    | StdDev   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------ |-------- |--------- |----------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| **FrelisSPO**   | **Plain**   | **Sqlite**   |  **16.44 μs** | **0.182 μs** | **0.161 μs** |  **1.00** |    **0.01** |  **1.5869** |   **4.91 KB** |        **1.00** |
| EFCore      | Plain   | Sqlite   | 228.27 μs | 0.881 μs | 0.781 μs | 13.88 |    0.14 | 21.4844 |  66.61 KB |       13.58 |
| Dapper      | Plain   | Sqlite   |  30.34 μs | 0.350 μs | 0.327 μs |  1.85 |    0.03 |  2.0752 |   6.38 KB |        1.30 |
| HandWritten | Plain   | Sqlite   |  17.63 μs | 0.069 μs | 0.062 μs |  1.07 |    0.01 |  0.5188 |   1.67 KB |        0.34 |
|             |         |          |           |          |          |       |         |         |           |             |
| **FrelisSPO**   | **Company** | **Sqlite**   |  **32.01 μs** | **0.224 μs** | **0.209 μs** |  **1.00** |    **0.01** |  **3.1738** |   **9.91 KB** |        **1.00** |
| EFCore      | Company | Sqlite   | 277.32 μs | 1.464 μs | 1.223 μs |  8.66 |    0.07 | 25.3906 |   78.6 KB |        7.93 |
| Dapper      | Company | Sqlite   |  40.17 μs | 0.407 μs | 0.361 μs |  1.25 |    0.01 |  2.0752 |   6.46 KB |        0.65 |
| HandWritten | Company | Sqlite   |  29.18 μs | 0.209 μs | 0.196 μs |  0.91 |    0.01 |  0.8545 |   2.62 KB |        0.26 |
|             |         |          |           |          |          |       |         |         |           |             |
| **FrelisSPO**   | **Secured** | **Sqlite**   |  **31.65 μs** | **0.267 μs** | **0.223 μs** |  **1.00** |    **0.01** |  **3.9063** |  **12.23 KB** |        **1.00** |
| EFCore      | Secured | Sqlite   | 234.95 μs | 1.248 μs | 0.974 μs |  7.42 |    0.06 | 21.4844 |  67.05 KB |        5.48 |
| Dapper      | Secured | Sqlite   |  33.75 μs | 0.314 μs | 0.278 μs |  1.07 |    0.01 |  1.9531 |   6.34 KB |        0.52 |
| HandWritten | Secured | Sqlite   |  21.54 μs | 0.125 μs | 0.117 μs |  0.68 |    0.01 |  0.6714 |   2.12 KB |        0.17 |
