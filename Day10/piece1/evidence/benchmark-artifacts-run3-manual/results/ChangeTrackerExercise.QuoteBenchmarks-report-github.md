```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-KNKHQP : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

IterationCount=20  RunStrategy=Throughput  WarmupCount=5  

```
| Method                       | Mean     | Error    | StdDev   | Ratio | RatioSD | Gen0      | Gen1      | Gen2     | Allocated | Alloc Ratio |
|----------------------------- |---------:|---------:|---------:|------:|--------:|----------:|----------:|---------:|----------:|------------:|
| AsTracking().ToListAsync()   | 44.26 ms | 0.860 ms | 0.990 ms |  1.00 |    0.03 | 1916.6667 | 1000.0000 | 416.6667 |  14.34 MB |        1.00 |
| AsNoTracking().ToListAsync() | 26.76 ms | 0.528 ms | 0.542 ms |  0.60 |    0.02 |  968.7500 |  500.0000 | 156.2500 |   6.66 MB |        0.46 |
