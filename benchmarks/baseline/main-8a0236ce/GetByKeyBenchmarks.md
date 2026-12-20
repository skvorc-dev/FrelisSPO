```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.14GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method      | Mean      | Error    | StdDev   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------ |----------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO  |  16.79 μs | 0.116 μs | 0.103 μs |  1.00 |    0.01 |  1.5869 |   5.02 KB |        1.00 |
| Dapper      |  25.02 μs | 0.164 μs | 0.137 μs |  1.49 |    0.01 |  1.0376 |   3.29 KB |        0.66 |
| EFCore      | 240.98 μs | 4.584 μs | 4.064 μs | 14.35 |    0.25 | 21.4844 |     67 KB |       13.36 |
| HandWritten |  18.49 μs | 0.179 μs | 0.168 μs |  1.10 |    0.01 |  0.5188 |   1.67 KB |        0.33 |
