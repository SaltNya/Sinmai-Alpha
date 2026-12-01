Unified slide tables

Run from the repository root:
  dotnet run --project tests/OfficialSlideParity/Tests.csproj -c Release
  dotnet run --project tests/SlideCallRedirect/Tests.csproj -c Release

Optional pipeline (ExperimentalSlideJudgment=true):
  ExperimentalSlideJudge/Unified contains this entire earlier refactor.
  SlideDefinition.Parse -> SlideTable.Build -> UnifiedSlideNoteData.TryParseInto
  publishes to the original CustomSlideNoteData fields without editing that class.
  The original source files are restored; the flag off uses their old pipeline.
  Only SlideDefinition understands legacy SC/TG1/DG1/DG2/DF1 spellings.
  One sensor-pair matrix is generated once. Custom lanes share the sampler,
  transition table and mirror/rotation conversion; fan rendering keeps its frame.
  NativeSlide identifies directed geometry (including redundant collinear nodes
  and arcs). Equivalent stock shapes keep the running game's type and ordered
  hit areas, including both side lanes of a standard fan.
  Tables are per note, prepared at chart load, with no global chart cache.
  Source geometry is released after compilation except for touch SV motion.

CompatibilityBaseline.json was captured BEFORE the table refactor on 2026-11-02.
It contains SHA-256 digests for 532 inputs/mirrors. Each digest covers all eight
star frames, all lanes, arrow coordinates/orientation/distance, hit panels and
push/release distances, end type, fan endpoint/visual rotation and touch motion.
Do not regenerate this fixture merely to make a regression pass.
220 unaffected snapshots remain bit-for-bit equal. All 70 non-fan stock-shaped
cases (including the optional Finale return-v) have separate exact assertions:
eight starts, four mirrors and eight star frames. Standard Wi-Fi checks another
768 lane tables, including alternate tail sensors. NativeJudgeReplay exercises
skip gates and manual progression offline. These tests use the captured 1.70
fixture and portable Unity substitutes; they do not run a Unity game session.
