```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.14GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-CNUJVU : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

InvocationCount=1  UnrollFactor=1  

```
| Method     | Mean      | Error     | StdDev    | Median    | Ratio | RatioSD | Allocated | Alloc Ratio |
|----------- |----------:|----------:|----------:|----------:|------:|--------:|----------:|------------:|
| FrankenSPO |  2.615 ms | 0.0581 ms | 0.1678 ms |  2.640 ms |  1.00 |    0.09 | 173.06 KB |        1.00 |
| Dapper     |  1.826 ms | 0.1040 ms | 0.3033 ms |  1.786 ms |  0.70 |    0.12 |  205.3 KB |        1.19 |
| EFCore     | 15.545 ms | 0.7261 ms | 2.0950 ms | 14.852 ms |  5.97 |    0.89 | 990.84 KB |        5.73 |
