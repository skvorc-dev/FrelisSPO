```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.14GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method     | Mean     | Error   | StdDev  | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|----------- |---------:|--------:|--------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO | 111.7 μs | 1.35 μs | 1.26 μs |  1.00 |    0.02 |  8.7891 |  27.24 KB |        1.00 |
| Dapper     | 106.3 μs | 0.79 μs | 0.74 μs |  0.95 |    0.01 |  4.1504 |  12.95 KB |        0.48 |
| EFCore     | 331.8 μs | 2.39 μs | 2.00 μs |  2.97 |    0.04 | 31.2500 |  97.15 KB |        3.57 |
