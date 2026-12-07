```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.114
  [Host]     : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3


```
| Method      | Mode    | Provider | Mean      | Error    | StdDev   | Median    | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------ |-------- |--------- |----------:|---------:|---------:|----------:|------:|--------:|--------:|----------:|------------:|
| **FrankenSPO**  | **Plain**   | **Sqlite**   |  **16.88 μs** | **0.258 μs** | **0.229 μs** |  **16.95 μs** |  **1.00** |    **0.02** |  **1.4648** |   **4.82 KB** |        **1.00** |
| EFCore      | Plain   | Sqlite   | 243.20 μs | 4.592 μs | 5.104 μs | 241.57 μs | 14.41 |    0.35 | 21.4844 |  66.61 KB |       13.82 |
| Dapper      | Plain   | Sqlite   |  31.63 μs | 0.465 μs | 0.363 μs |  31.58 μs |  1.87 |    0.03 |  2.0752 |   6.38 KB |        1.32 |
| HandWritten | Plain   | Sqlite   |  19.58 μs | 0.596 μs | 1.689 μs |  19.05 μs |  1.16 |    0.10 |  0.4883 |   1.67 KB |        0.35 |
|             |         |          |           |          |          |           |       |         |         |           |             |
| **FrankenSPO**  | **Company** | **Sqlite**   |  **34.57 μs** | **0.663 μs** | **0.588 μs** |  **34.45 μs** |  **1.00** |    **0.02** |  **3.1738** |   **9.77 KB** |        **1.00** |
| EFCore      | Company | Sqlite   | 300.41 μs | 5.908 μs | 8.844 μs | 300.27 μs |  8.69 |    0.29 | 25.3906 |   78.6 KB |        8.04 |
| Dapper      | Company | Sqlite   |  42.37 μs | 0.510 μs | 0.426 μs |  42.27 μs |  1.23 |    0.02 |  2.0752 |   6.46 KB |        0.66 |
| HandWritten | Company | Sqlite   |  30.40 μs | 0.582 μs | 0.486 μs |  30.24 μs |  0.88 |    0.02 |  0.8545 |   2.62 KB |        0.27 |
|             |         |          |           |          |          |           |       |         |         |           |             |
| **FrankenSPO**  | **Secured** | **Sqlite**   |  **31.34 μs** | **0.614 μs** | **0.992 μs** |  **31.20 μs** |  **1.00** |    **0.04** |  **3.4180** |  **10.92 KB** |        **1.00** |
| EFCore      | Secured | Sqlite   | 255.92 μs | 5.095 μs | 7.627 μs | 254.52 μs |  8.17 |    0.34 | 21.4844 |  67.05 KB |        6.14 |
| Dapper      | Secured | Sqlite   |  34.11 μs | 0.250 μs | 0.222 μs |  34.15 μs |  1.09 |    0.03 |  1.9531 |   6.34 KB |        0.58 |
| HandWritten | Secured | Sqlite   |  22.70 μs | 0.246 μs | 0.218 μs |  22.71 μs |  0.73 |    0.02 |  0.6714 |   2.12 KB |        0.19 |
