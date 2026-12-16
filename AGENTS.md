\# AGENTS.md — Dungeons N Academics



\## Stack \& Build Verification

\- \*\*Engine:\*\* Godot 4.7, Forward Plus renderer, Jolt Physics.

\- \*\*Language:\*\* C# (`.NET 8`, assembly `Dungeons N Academics`). Never write GDScript unless explicitly requested.

\- \*\*Verification:\*\* Run `dotnet build` after editing `.cs` files to verify zero compilation errors before finishing.



\## Non-Negotiable Architecture Rules

\- \*\*Interaction Contract:\*\* `Player.CheckInteraction()` only triggers on `CharacterBody3D` nodes in global group `Interactable` via `Call("Interaction", this)`. Pickups/triggers that use `Area3D` (`Coin`, `Door`) must use `body\_entered` signals—never convert them to `CharacterBody3D` or add them to `Interactable`.

\- \*\*Singletons:\*\* Access save/question state via `SaveManager.Instance`. `FileHandler` and `QuestionConversionHandler` are static APIs—do not instantiate them.

\- \*\*State Machine:\*\* `CombatStateMachine` indexes `CombatState` children strictly by exact node name (`TransitionTo("StateName")`). Always unsubscribe `QuestionManager` signals (`CorrectAnswer`, `WrongAnswer`, `QuestionSequenceEnded`) on state `Exit()`.

\- \*\*Physics Layers:\*\* Layer 1 = World, Layer 2 = Camera, Layer 3 = Puzzles, Layer 4 = PushBlock. Never alter temporary layer-4 bitmask toggles in `PushBlock.CanMove()` or move `PushButton.cs` off its root `CharacterBody3D`.

\- \*\*C# Godot 4 Syntax:\*\* Use Godot 4.7 C# APIs only (`\[Signal] public delegate void NameEventHandler(...)`, `QueueFree()`, `CharacterBody3D`). Never use Godot 3 names or GDScript idioms.



\## Scope \& Editing Discipline

\- Only modify files explicitly requested for the current task. Never refactor surrounding methods or restructure `.tscn` node trees without asking.

\- See `ARCHITECTURE.md` for full scene trees, signal maps, and script responsibilities.

