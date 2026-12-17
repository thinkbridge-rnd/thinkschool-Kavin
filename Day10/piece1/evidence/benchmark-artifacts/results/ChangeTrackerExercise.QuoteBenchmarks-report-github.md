```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-KNKHQP : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

IterationCount=20  RunStrategy=Throughput  WarmupCount=5  

```
| Method                       | Mean     | Error    | StdDev   | Ratio | RatioSD | Gen0      | Gen1     | Gen2     | Allocated | Alloc Ratio |
|----------------------------- |---------:|---------:|---------:|------:|--------:|----------:|---------:|---------:|----------:|------------:|
| AsTracking().ToListAsync()   | 49.11 ms | 1.598 ms | 1.710 ms |  1.00 |    0.05 | 1900.0000 | 900.0000 | 400.0000 |  14.34 MB |        1.00 |
| AsNoTracking().ToListAsync() | 33.49 ms | 1.384 ms | 1.594 ms |  0.68 |    0.04 | 1000.0000 | 562.5000 | 187.5000 |   6.66 MB |        0.46 |
