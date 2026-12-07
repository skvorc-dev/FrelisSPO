```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.114
  [Host]     : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3


```
| Method      | Mean      | Error     | StdDev    | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------ |----------:|----------:|----------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO  |  24.54 μs |  0.886 μs |  2.584 μs |  1.01 |    0.15 |  1.4648 |   4.81 KB |        1.00 |
| Dapper      |  35.04 μs |  1.282 μs |  3.677 μs |  1.44 |    0.21 |  0.9766 |   3.29 KB |        0.68 |
| EFCore      | 350.94 μs | 15.600 μs | 45.752 μs | 14.46 |    2.41 | 21.4844 |   66.9 KB |       13.90 |
| HandWritten |  21.44 μs |  0.572 μs |  1.670 μs |  0.88 |    0.11 |  0.5188 |   1.67 KB |        0.35 |
