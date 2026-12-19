```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]        : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  LaunchCount=3 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

Job=LaunchCount=3  MinIterationTime=100ms  IterationCount=30  
LaunchCount=3  WarmupCount=5  

```
| Method              | Size | Page | Mean        | Error      | StdDev     | Median      | P95         | Ratio | RatioSD | Allocated | Alloc Ratio |
|-------------------- |----- |----- |------------:|-----------:|-----------:|------------:|------------:|------:|--------:|----------:|------------:|
| AdoNetWithEfSql     | 10   | 1    |    52.45 ms |   0.340 ms |   0.929 ms |    52.22 ms |    53.90 ms |  0.96 |    0.03 |   9.89 KB |        0.07 |
| AdoNetWithDapperSql | 10   | 1    |    52.93 ms |   0.433 ms |   1.178 ms |    52.76 ms |    55.10 ms |  0.96 |    0.03 |  11.48 KB |        0.08 |
| DapperHandler       | 10   | 1    |    53.83 ms |   0.486 ms |   1.313 ms |    53.53 ms |    55.94 ms |  0.98 |    0.03 |  84.59 KB |        0.60 |
| EfHandler           | 10   | 1    |    54.92 ms |   0.494 ms |   1.368 ms |    54.79 ms |    57.27 ms |  1.00 |    0.03 | 141.66 KB |        1.00 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| DapperHandler       | 10   | 10   |    53.84 ms |   0.460 ms |   1.281 ms |    53.73 ms |    55.99 ms |  0.11 |    0.00 |   84.5 KB |        0.59 |
| AdoNetWithDapperSql | 10   | 10   |    54.69 ms |   0.400 ms |   1.095 ms |    54.45 ms |    56.73 ms |  0.11 |    0.00 |  11.35 KB |        0.08 |
| EfHandler           | 10   | 10   |   501.71 ms |   1.646 ms |   4.505 ms |   500.87 ms |   509.47 ms |  1.00 |    0.01 | 143.26 KB |        1.00 |
| AdoNetWithEfSql     | 10   | 10   |   509.50 ms |   6.397 ms |  17.402 ms |   502.07 ms |   544.17 ms |  1.02 |    0.04 |   9.84 KB |        0.07 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| AdoNetWithDapperSql | 100  | 1    |   508.51 ms |   2.763 ms |   7.181 ms |   505.66 ms |   520.25 ms |  0.90 |    0.18 |  67.14 KB |        0.31 |
| AdoNetWithEfSql     | 100  | 1    |   545.13 ms |  13.331 ms |  35.584 ms |   541.97 ms |   634.30 ms |  0.96 |    0.20 |  65.44 KB |        0.30 |
| DapperHandler       | 100  | 1    |   570.97 ms |  35.621 ms |  95.080 ms |   527.91 ms |   742.84 ms |  1.01 |    0.26 | 122.99 KB |        0.57 |
| EfHandler           | 100  | 1    |   611.79 ms |  85.447 ms | 231.010 ms |   520.38 ms | 1,091.10 ms |  1.08 |    0.47 | 217.15 KB |        1.00 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| DapperHandler       | 100  | 10   |   528.53 ms |   1.643 ms |   4.357 ms |   527.96 ms |   535.92 ms |  0.10 |    0.00 | 123.13 KB |        0.55 |
| AdoNetWithDapperSql | 100  | 10   |   590.79 ms |  12.775 ms |  34.970 ms |   581.76 ms |   666.36 ms |  0.11 |    0.01 |  67.23 KB |        0.30 |
| EfHandler           | 100  | 10   | 5,211.49 ms |  43.157 ms | 116.676 ms | 5,223.96 ms | 5,352.98 ms |  1.00 |    0.03 | 223.51 KB |        1.00 |
| AdoNetWithEfSql     | 100  | 10   | 5,642.68 ms | 151.035 ms | 405.747 ms | 5,550.31 ms | 6,633.32 ms |  1.08 |    0.08 |   65.6 KB |        0.29 |
