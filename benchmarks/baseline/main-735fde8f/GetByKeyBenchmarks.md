```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method      | Mean      | Error    | StdDev   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------ |----------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| FrelisSPO   |  16.31 μs | 0.109 μs | 0.102 μs |  1.00 |    0.01 |  1.5869 |   4.89 KB |        1.00 |
| Dapper      |  23.80 μs | 0.119 μs | 0.105 μs |  1.46 |    0.01 |  1.0681 |   3.29 KB |        0.67 |
| EFCore      | 221.21 μs | 0.774 μs | 0.686 μs | 13.56 |    0.09 | 21.4844 |  66.89 KB |       13.68 |
| HandWritten |  17.46 μs | 0.069 μs | 0.054 μs |  1.07 |    0.01 |  0.5188 |   1.67 KB |        0.34 |
