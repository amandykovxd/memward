# MemWard

Client-side anti-tamper building blocks for Unity games, MIT licensed.

> Work in progress. The engine-agnostic core (`netstandard2.1`) is being built first;
> the Unity package layer follows.

MemWard raises the cost of casual cheating (memory scanners such as Cheat Engine, hex-edited
saves, timer speed hacks). It does not stop a determined attacker who can read this source,
attach a debugger or patch your binary — nothing on the client can. Treat its detections as
signals to send to a server, not as proof.

## Building

```sh
dotnet build MemWard.sln
dotnet test MemWard.sln
```

## License

[MIT](LICENSE)
