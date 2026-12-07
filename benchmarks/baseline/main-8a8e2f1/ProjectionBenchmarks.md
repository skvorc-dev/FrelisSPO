```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.114
  [Host]     : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3


```
| Method     | Mean     | Error   | StdDev  | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|----------- |---------:|--------:|--------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO | 118.0 μs | 2.33 μs | 3.19 μs |  1.00 |    0.04 |  8.7891 |  27.01 KB |        1.00 |
| Dapper     | 115.6 μs | 2.24 μs | 2.49 μs |  0.98 |    0.03 |  4.1504 |  12.95 KB |        0.48 |
| EFCore     | 353.4 μs | 6.51 μs | 6.09 μs |  3.00 |    0.09 | 31.2500 |  97.15 KB |        3.60 |
