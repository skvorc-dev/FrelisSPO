```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.114
  [Host]     : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3
  Job-CNUJVU : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3

InvocationCount=1  UnrollFactor=1  

```
| Method     | Mean      | Error     | StdDev    | Median    | Ratio | RatioSD | Allocated | Alloc Ratio |
|----------- |----------:|----------:|----------:|----------:|------:|--------:|----------:|------------:|
| FrankenSPO |  2.792 ms | 0.1138 ms | 0.3246 ms |  2.683 ms |  1.01 |    0.16 | 172.71 KB |        1.00 |
| Dapper     |  1.988 ms | 0.1279 ms | 0.3731 ms |  2.013 ms |  0.72 |    0.16 |  205.3 KB |        1.19 |
| EFCore     | 14.404 ms | 0.9326 ms | 2.7497 ms | 14.895 ms |  5.22 |    1.14 | 990.84 KB |        5.74 |
