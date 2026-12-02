# Game shaders

`*.fx` files here are compiled to `*.mgfxo` (OpenGL) by the normal build **on Windows**, using the
MonoGame shader compiler (`mgfxc`) from the repo's tool manifest (`.config/dotnet-tools.json`). The
first build runs `dotnet tool restore` (needs internet once). Only changed shaders are recompiled.

- Commit the compiled `.mgfxo` files: other machines (and cloud sessions, which can't compile
  shaders) load them as they are.
- On Linux / macOS the build skips compiling (MonoGame needs Wine there) and uses the committed
  `.mgfxo` files.
- Shader errors show in the build output like code errors.

The `.fx` files one folder up are from the original game and aren't compiled or used.
