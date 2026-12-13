using System.Globalization;
using System.Text;
using System.Text.Json;
using VocalB1.Core.Abstractions;
using VocalB1.Core.Configuration;
using VocalB1.Core.Dictionaries;
using VocalB1.Core.Diagnostics;
using VocalB1.Core.Library;
using VocalB1.Core.Models;
using VocalB1.Core.Pitch;
using VocalB1.Core.Scripting;
using VocalB1.Core.Serialization;
using VocalB1.Engine.Audio;
using VocalB1.Engine.Bridge;

namespace VocalB1.SelfTest;

/// <summary>
/// Dependency-free self-test program:
///   dotnet run --project ui/tests/VocalB1.SelfTest            (models / pitch / audio / engine handshake)
///   dotnet run --project ui/tests/VocalB1.SelfTest -- --render (also runs one end-to-end synthesis)
/// </summary>
internal static class Program
{
    private static int _failures;
    private static int _total;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var runRender = args.Contains("--render", StringComparer.OrdinalIgnoreCase);

        Console.WriteLine("VocalB1 UI 底层自检");
        Console.WriteLine("──────────────────────────────");

        TestPitchMath();
        TestProjectJson();
        TestSpatial();
        TestPitchRaster();
        TestAutoPitchTuning();
        TestNodeGraph();
        TestNodeScriptSandbox();
        TestNodeScriptInstaller();
        TestDictionary();
        TestLyricPhrase();
        TestUstImport();
        TestWaveform();
        TestSegmentLayout();
        TestTimbreProfile();
        TestProjectFactory();
        TestVoicebankResolver();
        TestVoicebankAnalysisStore();
        TestMeasuredFormants();
        TestLocalization();
        await TestEngineHandshakeAsync(runRender);
        await TestRenderAsync(runRender);

        Console.WriteLine("──────────────────────────────");
        Console.WriteLine($"总计 {_total} 项，失败 {_failures} 项");
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // 1. Pitch parsing
    // ------------------------------------------------------------------
    private static void TestPitchMath()
    {
        CheckPitch("C4", 0);
        CheckPitch("G4", 7);
        CheckPitch("A4", 9);
        CheckPitch("440Hz", 9);
        CheckPitch("1D", 14);
        CheckPitch("-1C", -12);
        CheckPitch("0C#", 1);

        Check("PitchMath 反向格式化 C4", PitchMath.ToPitchName(0) == "C4");
        Check("PitchMath 反向格式化 G4", PitchMath.ToPitchName(7) == "G4");
        Check("PitchMath 反向格式化 C3", PitchMath.ToPitchName(-12) == "C3");
        Check("PitchMath 非法输入被拒绝", !PitchMath.TryParseSemitones("H9", out _));
    }

    private static void CheckPitch(string text, double expected)
    {
        var ok = PitchMath.TryParseSemitones(text, out var value) && Math.Abs(value - expected) < 0.011;
        Check($"PitchMath 解析 \"{text}\" → {expected}", ok, ok ? null : $"实际 {value}");
    }

    // ------------------------------------------------------------------
    // 2. Project JSON round-trip (three data-block libraries)
    // ------------------------------------------------------------------
    private static void TestProjectJson()
    {
        var project = new ProjectDocument
        {
            Name = "自检工程",
            Bpm = 100,
            BeatsPerBar = 4,
            BeatUnit = 4,
        };

        var leadLyric = new LyricDocument
        {
            Name = "主唱歌词",
            Segments =
            [
                new VoiceSegment { Audio = @"voicebank\_で.wav", SrcPitch = "D4", DstPitch = "G4", BeatStart = 1, BeatEnd = 2, Vowel = "e" },
                new VoiceSegment { Audio = @"voicebank\_い.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 2, BeatEnd = 3.5, Vowel = "i" },
            ],
            PitchLine =
            [
                new PitchPoint { Beat = 1, Pitch = "G4" },
                new PitchPoint { Beat = 3.5, Pitch = null },
            ],
        };
        var harmonyLyric = new LyricDocument
        {
            Name = "和声歌词",
            Segments =
            [
                new VoiceSegment { Audio = @"voicebank\_あ.wav", SrcPitch = "D4", DstPitch = "C4", BeatStart = 1, BeatEnd = 4, Vowel = "a" },
            ],
        };
        var leadParameters = new ParameterSet { Name = "主唱参数" };
        leadParameters.Base.ApScale = 0.42;
        var harmonyParameters = new ParameterSet { Name = "和声参数" };
        harmonyParameters.Base.ApScale = 0.11;
        harmonyParameters.Base.BandRatios = [1, 2, 3, 4, 5, 6, 7, 8];
        var harmonyVowel = harmonyParameters.Graph.Add(NodeKind.VowelManager, 30, 24);
        harmonyVowel.FormantIndex = 1;
        var harmonyPosition = harmonyParameters.Graph.Add(NodeKind.FormantPosition, 300, 24);
        var harmonyOutput = harmonyParameters.Graph.Add(NodeKind.ParameterOutput, 560, 24);
        harmonyParameters.Graph.Connect(harmonyVowel.Id, 0, harmonyPosition.Id, 1);
        harmonyParameters.Graph.Connect(harmonyPosition.Id, 0, harmonyOutput.Id,
            ParameterNodeGraph.PositionSocket);

        project.Lyrics.AddRange([leadLyric, harmonyLyric]);
        project.ParameterSets.AddRange([leadParameters, harmonyParameters]);
        project.Singers.Add(new SingerDocument
        {
            Name = "主唱",
            LibraryRoot = @"voicebank\lead",
            LyricId = leadLyric.Id,
            ParameterSetId = leadParameters.Id,
        });
        project.Singers.Add(new SingerDocument
        {
            Name = "和声",
            LibraryRoot = @"voicebank\harmony",
            LyricId = harmonyLyric.Id,
            ParameterSetId = harmonyParameters.Id,
        });

        var json = ProjectJson.Serialize(project);
        var back = ProjectJson.Deserialize(json);

        Check("JSON 往返：名称", back.Name == "自检工程");
        Check("JSON 往返：三类数据块数量",
            back.Lyrics.Count == 2 && back.ParameterSets.Count == 2 && back.Singers.Count == 2);
        Check("JSON 往返：歌手的声库与绑定独立",
            back.Singers[0].LibraryRoot == @"voicebank\lead"
            && back.Singers[1].LibraryRoot == @"voicebank\harmony"
            && back.Singers[0].LyricId == back.Lyrics[0].Id
            && back.Singers[1].ParameterSetId == back.ParameterSets[1].Id);
        Check("JSON 往返：歌词段数与元音",
            back.Lyrics[0].Segments.Count == 2 && back.Lyrics[1].Segments.Count == 1
            && back.Lyrics[0].Segments[0].Vowel == "e");
        Check("JSON 往返：参数按数据块独立",
            Math.Abs(back.ParameterSets[0].Base.ApScale - 0.42) < 1e-9
            && Math.Abs(back.ParameterSets[1].Base.ApScale - 0.11) < 1e-9);
        Check("JSON 往返：频段增益保留",
            back.ParameterSets[1].Base.BandRatios is [1, 2, 3, 4, 5, 6, 7, 8]);
        Check("JSON 往返：节点图保留",
            back.ParameterSets[1].Graph.GroupFor("formant.F2") is not null
            && back.ParameterSets[1].Graph.Nodes.Count(n => n.Kind == NodeKind.ParameterOutput) == 1
            && back.ParameterSets[1].Graph.Nodes.Any(n => n.Kind == NodeKind.VowelManager)
            && back.ParameterSets[1].Graph.Links.Count == 2);
        Check("JSON 往返：音高曲线已栅格化", back.Lyrics[0].PitchRaster is { HasValues: true }
            && back.Lyrics[0].PitchLine.Count == 0);
        Check("JSON 往返：栅格音高保留 G4", back.Lyrics[0].PitchRaster is { } rasterBack
            && rasterBack.Values[0] is { } firstValue && Math.Abs(firstValue - 7) < 1e-6);
        Check("JSON 使用 camelCase",
            json.Contains("\"beatStart\"") && json.Contains("\"pitchLine\"")
            && json.Contains("\"lyrics\"") && json.Contains("\"parameterSets\"") && json.Contains("\"singers\""));
        Check("v3 工程不是只读", !back.IsLegacyReadOnly);
        Check("工程带格式标识与版本号",
            back.Format == ProjectDocument.FormatName && back.FormatVersion == "4.0");
        Check("工程扩展名识别：.vbp 与旧 .vbproj.json",
            ProjectJson.IsProjectFile("song.vbp")
            && ProjectJson.IsProjectFile("song.vbproj.json")
            && ProjectJson.IsProjectFile("SONG.VBP")
            && !ProjectJson.IsProjectFile("song.json"));

        var issues = ProjectValidator.Validate(project, checkAudioFiles: false);
        Check("校验器接受合法工程", !ProjectValidator.HasError(issues),
            string.Join("; ", issues.Select(i => i.Message)));

        const string legacyJson = """
            {
              "name": "旧工程",
              "bpm": 120,
              "segments": [
                { "audio": "voicebank\\_あ.wav", "srcPitch": "D4", "dstPitch": "G4", "beatStart": 1, "beatEnd": 2 }
              ],
              "pitchLine": [ { "beat": 1, "pitch": "G4" } ],
              "settings": { "apScale": 0.33 }
            }
            """;
        var legacy = ProjectJson.Deserialize(legacyJson);
        Check("旧格式工程转换为 v3 只读对象",
            legacy.IsLegacyReadOnly && legacy.Singers.Count == 1 && legacy.Lyrics.Count == 1
            && legacy.Lyrics[0].Segments.Count == 1
            && Math.Abs(legacy.ParameterSets[0].Base.ApScale - 0.33) < 1e-9);
    }

    // ------------------------------------------------------------------
    // 2b. Spatial trajectory solver
    // ------------------------------------------------------------------
    private static void TestSpatial()
    {
        var disabled = SpatialSolver.Solve(new SpatialTrajectory
        {
            X = [new SpatialPoint { Beat = 1, Value = 1 }],
        }, 8, 4);
        Check("空间解算：未启用时返回 null", disabled is null);

        var empty = SpatialSolver.Solve(new SpatialTrajectory { Enabled = true }, 8, 4);
        Check("空间解算：没有关键帧时返回 null", empty is null);

        var trajectory = new SpatialTrajectory
        {
            Enabled = true,
            X =
            [
                new SpatialPoint { Beat = 5, Value = 1 },
                new SpatialPoint { Beat = 1, Value = -1 },
            ],
            Y =
            [
                new SpatialPoint { Beat = 1, Value = 0 },
                new SpatialPoint { Beat = 5, Value = 1 },
            ],
        };

        var frames = SpatialSolver.Solve(trajectory, 17, 4);
        Check("空间解算：启用后产生逐帧数据", frames is not null && frames.Pan.Length == 17);
        if (frames is null)
            return;

        Check("空间解算：X 轴按拍插值到左右声像",
            Math.Abs(frames.Pan[0] + 1) < 0.02
            && Math.Abs(frames.Pan[8]) < 0.02
            && Math.Abs(frames.Pan[16] - 1) < 0.02,
            $"{frames.Pan[0]:F2}/{frames.Pan[8]:F2}/{frames.Pan[16]:F2}");

        Check("空间解算：Y 轴由近到远衰减", Math.Abs(frames.Gain[0] - 1) < 0.01
            && frames.Gain[16] < frames.Gain[0]
            && Math.Abs(frames.Gain[16] - 1.0 / 3.0) < 0.01,
            $"{frames.Gain[0]:F3}→{frames.Gain[16]:F3}");

        Check("空间解算：高频滚降随距离单调下降",
            Math.Abs(frames.CutoffHz[0] - SpatialSolver.MaxCutoffHz) < 1
            && Math.Abs(frames.CutoffHz[16] - SpatialSolver.MinCutoffHz) < 1
            && frames.CutoffHz.Zip(frames.CutoffHz.Skip(1)).All(pair => pair.Second <= pair.First + 1e-9),
            $"{frames.CutoffHz[0]:F0}→{frames.CutoffHz[16]:F0}");

        var high = trajectory.Clone();
        high.Z = [new SpatialPoint { Beat = 1, Value = 1 }];
        var highFrames = SpatialSolver.Solve(high, 17, 4);
        Check("空间解算：Z 轴抬高截止频率",
            highFrames is not null && highFrames.CutoffHz[16] > frames.CutoffHz[16] * 1.5);

        var project = new ProjectDocument { Name = "空间工程" };
        var singer = new SingerDocument { Name = "空间歌手" };
        singer.Spatial.Enabled = true;
        singer.Spatial.X.Add(new SpatialPoint { Beat = 2, Value = -0.5 });
        singer.Spatial.Y.Add(new SpatialPoint { Beat = 6, Value = 0.8 });
        project.Singers.Add(singer);

        var json = ProjectJson.Serialize(project);
        var back = ProjectJson.Deserialize(json);
        Check("空间：JSON 往返保留轨迹",
            back.Singers.Count == 1
            && back.Singers[0].Spatial.Enabled
            && back.Singers[0].Spatial.X.Count == 1
            && Math.Abs(back.Singers[0].Spatial.X[0].Value + 0.5) < 1e-9
            && back.Singers[0].Spatial.Y.Count == 1);
        Check("空间：JSON 使用 camelCase", json.Contains("\"spatial\"") && json.Contains("\"x\""));

        var legacy = ProjectJson.Deserialize("{\"formatVersion\":\"3.0\",\"singers\":[{\"name\":\"旧\"}]}");
        Check("空间：旧工程默认关闭且无关键帧",
            legacy.Singers.Count == 1
            && !legacy.Singers[0].Spatial.Enabled
            && !legacy.Singers[0].Spatial.HasPoints);

        var strays = new SpatialTrajectory
        {
            X = [new SpatialPoint { Beat = double.NaN, Value = 0 }, new SpatialPoint { Beat = 3, Value = 9 }],
        };
        strays.Normalize();
        Check("空间：清洗非有限值并钳制范围",
            strays.X.Count == 1 && Math.Abs(strays.X[0].Beat - 3) < 1e-9
            && Math.Abs(strays.X[0].Value - 1) < 1e-9);
    }

    // ------------------------------------------------------------------
    // 1b. Automatic PIT articulation timing (physiological attack model)
    // ------------------------------------------------------------------
    private static void TestAutoPitchTuning()
    {
        var lyric = new LyricDocument();
        var first = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "D4", BeatStart = 0, BeatEnd = 4 };
        var second = new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 4, BeatEnd = 8 };
        lyric.Segments.Add(first);
        lyric.Segments.Add(second);

        AutoPitchCurve.Apply(lyric, second, 120);
        var contour = lyric.PitchLine
            .Where(p => p.IsAutoPitch && p.SegmentId == second.Id)
            .OrderBy(p => p.Beat)
            .ToList();

        // 200 ms at 120 BPM = 0.4 beat, and the peak sits at 40 ms (one fifth of the window).
        var peak = contour.FirstOrDefault(p => Math.Abs(p.Beat - 4.08) < 1e-6);
        var peakValue = parse(peak?.Pitch);
        Check("自动 PIT：过冲峰值位于起音 40 ms 处", Math.Abs(peakValue - 4.9) < 1e-6,
            peak is null ? "缺少节点" : $"实际 {peakValue:0.####}");

        var cent = (peakValue - 4.0) * 100.0;
        Check("自动 PIT：过冲幅度落在 20-120 cent", cent >= 20 && cent <= 120, $"实际 {cent:0.#} cent");

        var settle = contour.FirstOrDefault(p => Math.Abs(p.Beat - 4.4) < 1e-6);
        Check("自动 PIT：200 ms 内收敛到本音",
            settle is not null && Math.Abs(parse(settle.Pitch) - 4.0) < 1e-9);

        // The last note keeps its steady pitch to the end: no closing fall after the attack.
        Check("自动 PIT：末音收尾保持稳态",
            contour.Where(p => p.Beat > 4.45).All(p => parse(p.Pitch) >= 4.0 - 1e-9));

        // Sparse curves must also hold the pitch to the note end, otherwise a note before a rest
        // would stop drawing right after its attack.
        var lineLyric = new LyricDocument();
        var lineFirst = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "D4", BeatStart = 0, BeatEnd = 4 };
        lineLyric.Segments.Add(lineFirst);
        lineLyric.Segments.Add(new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 6, BeatEnd = 10 });
        AutoPitchCurve.Apply(lineLyric, lineFirst, 120);
        Check("自动 PIT：稀疏曲线稳态覆盖到音块末尾",
            lineLyric.PitchLine.Any(p => p.IsAutoPitch && p.SegmentId == lineFirst.Id
                && p.Beat > 3.99 && Math.Abs(parse(p.Pitch) - 2.0) < 1e-9));

        // A gap breaks the phrase: the next note still starts from the previous note's pitch.
        var gap = new LyricDocument();
        var gapFirst = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "D4", BeatStart = 0, BeatEnd = 4 };
        var gapSecond = new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 6, BeatEnd = 10 };
        gap.Segments.Add(gapFirst);
        gap.Segments.Add(gapSecond);
        gap.PitchLine.Add(new PitchPoint { SegmentId = gapSecond.Id, IsEdgeAnchor = true, Beat = 6, Pitch = "E4" });
        AutoPitchCurve.Apply(gap, gapSecond, 120);
        var gapStart = gap.PitchLine.First(p =>
            p.SegmentId == gapSecond.Id && p.IsEdgeAnchor && !p.IsTransition
            && Math.Abs(p.Beat - 6) < 1e-6);
        Check("自动 PIT：断开处从上一音音高起音",
            Math.Abs(parse(gapStart.Pitch) - 2.0) < 1e-9, gapStart.Pitch);

        // Raster mode must keep a visible steady line even when only articulation cells were written.
        var rasterLyric = new LyricDocument();
        var rasterNote = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 0, BeatEnd = 4 };
        rasterLyric.Segments.Add(rasterNote);
        var raster = new PitchRaster();
        raster.SetValue(0, -5.0);
        rasterLyric.PitchRaster = raster;
        AutoPitchCurve.Apply(rasterLyric, rasterNote, 120);
        var bodyIndex = raster.IndexOfBeat(2.0);
        var bodyValue = bodyIndex >= 0 && bodyIndex < raster.Values.Count ? raster.Values[bodyIndex] : null;
        Check("自动 PIT：栅格模式补齐稳态曲线",
            bodyValue is { } steady && Math.Abs(steady - 4.0) < 1e-9,
            bodyValue?.ToString(CultureInfo.InvariantCulture) ?? "空");

        // An imported or hand-painted curve must survive an edit: only holes are filled.
        var paintedLyric = new LyricDocument();
        var paintedNote = new VoiceSegment
        {
            Audio = "a.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 0, BeatEnd = 4,
        };
        paintedLyric.Segments.Add(paintedNote);
        var paintedRaster = new PitchRaster { StartBeat = 0 };
        for (var index = 0; index <= paintedRaster.IndexOfBeat(4 - 1e-9); index++)
            paintedRaster.SetValue(index, 4.0);
        paintedRaster.SetValue(paintedRaster.IndexOfBeat(0.06), 5.0);
        paintedRaster.SetValue(paintedRaster.IndexOfBeat(3.5), 3.0);
        paintedLyric.PitchRaster = paintedRaster;

        AutoPitchCurve.Apply(paintedLyric, paintedNote, 120);
        Check("自动 PIT：不覆盖手绘栅格音头",
            Math.Abs((paintedRaster.ValueAt(0.06) ?? 0) - 5.0) < 1e-9);
        Check("自动 PIT：不覆盖手绘栅格尾部",
            Math.Abs((paintedRaster.ValueAt(3.5) ?? 0) - 3.0) < 1e-9);

        // A raster that only repeats the note pitch is unshaped: the attack is still generated.
        var flatLyric = new LyricDocument();
        var flatNote = new VoiceSegment
        {
            Audio = "a.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 0, BeatEnd = 4,
        };
        flatLyric.Segments.Add(flatNote);
        var flatRaster = new PitchRaster { StartBeat = 0 };
        for (var index = 0; index <= flatRaster.IndexOfBeat(4 - 1e-9); index++)
            flatRaster.SetValue(index, 4.0);
        flatLyric.PitchRaster = flatRaster;

        AutoPitchCurve.Apply(flatLyric, flatNote, 120);
        var flatPeak = flatRaster.ValueAt(0.08) ?? 0;
        Check("自动 PIT：平坦栅格仍生成起音", flatPeak > 4.5, $"{flatPeak:0.####}");

        // Same wall-clock attack at another tempo: 60 BPM -> 0.2 beat.
        var slow = new LyricDocument();
        slow.Segments.Add(new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "D4", BeatStart = 0, BeatEnd = 4 });
        var slowSecond = new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 4, BeatEnd = 8 };
        slow.Segments.Add(slowSecond);
        AutoPitchCurve.Apply(slow, slowSecond, 60);
        var slowContour = slow.PitchLine
            .Where(p => p.IsAutoPitch && p.SegmentId == slowSecond.Id)
            .OrderBy(p => p.Beat)
            .ToList();
        Check("自动 PIT：起音时长随速度换算为固定毫秒",
            slowContour.Any(p => Math.Abs(p.Beat - 4.2) < 1e-6));

        static double parse(string? text) =>
            text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value
                : double.NaN;
    }

    // ------------------------------------------------------------------
    // 2c. Raster pitch curve (brush editing)
    // ------------------------------------------------------------------
    private static void TestPitchRaster()
    {
        var raster = new PitchRaster();
        Check("音高位图：空格子视为未覆盖", raster.ValueAt(1) is null && !raster.HasValues);

        raster.Paint(1, 1.5, 7);
        Check("音高位图：画笔按 1/128 拍写入",
            raster.IndexOfBeat(1.5) == 64
            && raster.ValueAt(1.1) is { } painted && Math.Abs(painted - 7) < 1e-9
            && raster.ValueAt(2) is null,
            $"index1.5={raster.IndexOfBeat(1.5)}");

        raster.SetValue(10, 7.375);
        Check("音高位图：音高以连续半音保存",
            raster.ValueAt(1.08) is { } fine && Math.Abs(fine - 7.375) < 1e-9);

        var jitter = new PitchRaster();
        for (var i = 0; i < 16; i++)
            jitter.SetValue(i, i % 2 == 0 ? 60 : 64);
        jitter.Smooth(0, 15, 2);
        Check("音高位图：防抖平滑降低抖动幅度",
            jitter.Values.OfType<double>().Max() < 64
            && jitter.Values.OfType<double>().Min() > 60);

        raster.SetValue(70, null);
        var encoded = raster.ToPitchPoints();
        Check("音高位图：渲染点按变化压缩并编码 KEEP",
            encoded.Count >= 2
            && encoded[0].Pitch == "7"
            && encoded[^1].Pitch == "KEEP",
            string.Join(",", encoded.Select(p => $"{p.Beat:0.###}={p.Pitch ?? "null"}")));

        var legacy = new LyricDocument
        {
            PitchLine =
            [
                new PitchPoint { Beat = 1, Pitch = "G4" },
                new PitchPoint { Beat = 2, Pitch = "A4" },
            ],
        };
        var migrated = PitchRaster.FromPitchLine(legacy.BuildRenderPitchLine());
        Check("音高位图：旧曲线按 smoothstep 栅格化",
            migrated is not null
            && migrated.ValueAt(1.0) is { } start && Math.Abs(start - 7) < 1e-3
            && migrated.ValueAt(1.5) is { } mid && Math.Abs(mid - 8) < 0.05
            && migrated.ValueAt(1.99) is { } tail && tail > 8.9);

        var project = new ProjectDocument { Name = "位图工程" };
        var lyric = new LyricDocument { Name = "位图歌词" };
        lyric.PitchRaster = new PitchRaster();
        lyric.PitchRaster.Paint(1, 2, 7);
        lyric.PitchRaster.SetValue(96, double.NaN);
        project.Lyrics.Add(lyric);
        var back = ProjectJson.Deserialize(ProjectJson.Serialize(project));
        Check("音高位图：JSON 往返保留曲线",
            back.Lyrics.Count == 1
            && back.Lyrics[0].PitchRaster is { HasValues: true }
            && back.Lyrics[0].PitchRaster!.ValueAt(1.2) is { } value && Math.Abs(value - 7) < 1e-6
            && back.Lyrics[0].PitchRaster!.ValueAt(1.75) is { } silent && double.IsNaN(silent));

        var track = new LyricDocument();
        track.PitchRaster = new PitchRaster();
        track.PitchRaster.Paint(2, 3, 5);
        track.PitchRaster.ShiftRange(2, 3, 1, 2);
        Check("音高位图：随音符平移并移调",
            track.PitchRaster.ValueAt(2.2) is null
            && track.PitchRaster.ValueAt(3.2) is { } moved && Math.Abs(moved - 7) < 1e-6);
    }

    // ------------------------------------------------------------------
    // 2b. Node graph evaluation
    // ------------------------------------------------------------------
    private static void TestNodeGraph()
    {
        var profile = VoicebankFormantProfile.Load(null);

        Check("节点目录：包含时间输入、数学与声库/汇总节点",
            NodeCatalog.All.Count >= 26
            && NodeCatalog.All.Any(d => d.Kind == NodeKind.TimeInput)
            && NodeCatalog.All.Any(d => d.Kind == NodeKind.VoicebankData)
            && NodeCatalog.All.Any(d => d.Kind == NodeKind.FieldDecompose)
            && NodeCatalog.All.Count(d => d.Category == NodeCatalog.CategoryMath) >= 10
            && NodeCatalog.All.Count(d => d.Category == NodeCatalog.CategorySummary) == 4);

        // Four arithmetic nodes fill the four breath inputs of the summary node.
        var arithmetic = new ParameterNodeGraph();
        var breath = arithmetic.Add(NodeKind.BreathParameters, 300, 0);
        var outNode = arithmetic.Add(NodeKind.ParameterOutput, 600, 0);
        arithmetic.Connect(breath.Id, 0, outNode.Id, ParameterNodeGraph.BreathSocket);
        foreach (var (kind, first, second, index) in new[]
                 {
                     (NodeKind.Add, 1.0, 2.0, 0),
                     (NodeKind.Subtract, 5.0, 2.0, 1),
                     (NodeKind.Multiply, 3.0, 4.0, 2),
                     (NodeKind.Divide, 8.0, 2.0, 3),
                 })
        {
            var left = arithmetic.Add(NodeKind.Number, 0, 0);
            left.Value = first;
            var right = arithmetic.Add(NodeKind.Number, 0, 100);
            right.Value = second;
            var op = arithmetic.Add(kind, 200, 0);
            arithmetic.Connect(left.Id, 0, op.Id, 0);
            arithmetic.Connect(right.Id, 0, op.Id, 1);
            arithmetic.Connect(op.Id, 0, breath.Id, index);
        }

        var arithmeticValues = new NodeGraphEvaluator(arithmetic, Globals(), profile, key => 0)
            .EvaluateOutputs();
        Check("节点图：加减乘除写入气声汇总",
            Math.Abs(arithmeticValues["breathyThr"] - 3) < 1e-9
            && Math.Abs(arithmeticValues["apScale"] - 3) < 1e-9
            && Math.Abs(arithmeticValues["apMax"] - 12) < 1e-9
            && Math.Abs(arithmeticValues["breathGain"] - 4) < 1e-9);

        var zero = new ParameterNodeGraph();
        var zeroLeft = zero.Add(NodeKind.Number, 0, 0);
        zeroLeft.Value = 7;
        var zeroRight = zero.Add(NodeKind.Number, 0, 100);
        zeroRight.Value = 0;
        var zeroDivide = zero.Add(NodeKind.Divide, 200, 0);
        var zeroBreath = zero.Add(NodeKind.BreathParameters, 400, 0);
        var zeroOutput = zero.Add(NodeKind.ParameterOutput, 600, 0);
        zero.Connect(zeroLeft.Id, 0, zeroDivide.Id, 0);
        zero.Connect(zeroRight.Id, 0, zeroDivide.Id, 1);
        zero.Connect(zeroDivide.Id, 0, zeroBreath.Id, 3);
        zero.Connect(zeroBreath.Id, 0, zeroOutput.Id, ParameterNodeGraph.BreathSocket);
        var zeroValues = new NodeGraphEvaluator(zero, Globals(), profile, key => 0).EvaluateOutputs();
        Check("节点图：除零返回被除数",
            zeroValues.TryGetValue("breathGain", out var divided) && Math.Abs(divided - 7) < 1e-9);

        var graph = new ParameterNodeGraph();
        var number = graph.Add(NodeKind.Number, 0, 0);
        number.Value = 3;
        var graphBreath = graph.Add(NodeKind.BreathParameters, 300, 0);
        var output = graph.Add(NodeKind.ParameterOutput, 600, 0);
        graph.Connect(number.Id, 0, graphBreath.Id, 3);
        graph.Connect(graphBreath.Id, 0, output.Id, ParameterNodeGraph.BreathSocket);

        var values = new NodeGraphEvaluator(graph, Globals(), profile, key => 1.0).EvaluateOutputs();
        Check("节点图：数值节点写入气声汇总",
            values.TryGetValue("breathGain", out var written) && Math.Abs(written - 3) < 1e-9,
            values.TryGetValue("breathGain", out var v) ? v.ToString("F3") : "缺少输出");

        var remap = new ParameterNodeGraph();
        var source = remap.Add(NodeKind.Number, 0, 0);
        source.Value = 5;
        var map = remap.Add(NodeKind.MapRange, 200, 0);
        map.SetInputDefault(1, 0);
        map.SetInputDefault(2, 10);
        map.SetInputDefault(3, 0);
        map.SetInputDefault(4, 1);
        var remapBreath = remap.Add(NodeKind.BreathParameters, 400, 0);
        var remapOutput = remap.Add(NodeKind.ParameterOutput, 600, 0);
        remap.Connect(source.Id, 0, map.Id, 0);
        remap.Connect(map.Id, 0, remapBreath.Id, 1);
        remap.Connect(remapBreath.Id, 0, remapOutput.Id, ParameterNodeGraph.BreathSocket);
        var mapped = new NodeGraphEvaluator(remap, Globals(), profile, key => 1.0).EvaluateOutputs();
        Check("节点图：范围映射钳制并重映射",
            mapped.TryGetValue("apScale", out var ap) && Math.Abs(ap - 0.5) < 1e-9);

        var cycle = new ParameterNodeGraph();
        var a = cycle.Add(NodeKind.MathUnary, 0, 0);
        var b = cycle.Add(NodeKind.MathUnary, 200, 0);
        var cycleBreath = cycle.Add(NodeKind.BreathParameters, 400, 0);
        var cycleOutput = cycle.Add(NodeKind.ParameterOutput, 600, 0);
        cycle.Connect(a.Id, 0, b.Id, 0);
        cycle.Connect(b.Id, 0, a.Id, 0);
        cycle.Connect(b.Id, 0, cycleBreath.Id, 3);
        cycle.Connect(cycleBreath.Id, 0, cycleOutput.Id, ParameterNodeGraph.BreathSocket);
        var cycleDetected = false;
        try
        {
            new NodeGraphEvaluator(cycle, Globals(), profile, key => 1.0).EvaluateOutputs();
        }
        catch (VocalB1.Core.Diagnostics.StageException)
        {
            cycleDetected = true;
        }
        Check("节点图：循环连接抛出结构化错误", cycleDetected);

        var defaultGraph = ParameterNodeGraph.CreateFormantDefault();
        var defaultValues = new NodeGraphEvaluator(defaultGraph, Globals("i"), profile,
            key => ParameterKeys.Get(key).Default).EvaluateOutputs();
        Check("节点图：默认图含四个汇总节点与一个输出节点",
            defaultGraph.Nodes.Count(n => n.Kind == NodeKind.ParameterOutput) == 1
            && defaultGraph.Nodes.Count(n => n.Kind == NodeKind.VoicebankData) >= 1
            && defaultGraph.Nodes.Count(n => n.Kind == NodeKind.FormantPosition) == 1
            && defaultGraph.Nodes.Count(n => n.Kind == NodeKind.FormantGain) == 1
            && defaultGraph.Nodes.Count(n => n.Kind == NodeKind.FormantBandwidth) == 1
            && defaultGraph.Nodes.Count(n => n.Kind == NodeKind.BreathParameters) == 1);
        Check("节点图：默认图接通四路输出",
            defaultGraph.WrittenKeys().Contains("formant.F1")
            && defaultGraph.WrittenKeys().Contains("formant.BW7")
            && defaultGraph.WrittenKeys().Contains("breathGain")
            && Enumerable.Range(1, 7).All(i =>
                defaultValues.ContainsKey($"{ParameterKeys.FormantPrefix}{i}")));

        // An unwired summary input keeps the baseline value of its key (voicebank / lyric / settings).
        var fallbackGraph = new ParameterNodeGraph();
        var fallbackGroup = fallbackGraph.Add(NodeKind.FormantPosition, 0, 0);
        var fallbackOutput = fallbackGraph.Add(NodeKind.ParameterOutput, 300, 0);
        fallbackGraph.Connect(fallbackGroup.Id, 0, fallbackOutput.Id, ParameterNodeGraph.PositionSocket);
        var fallbackValues = new NodeGraphEvaluator(fallbackGraph, Globals(), profile, key => 1234)
            .EvaluateOutputs();
        Check("节点图：汇总未连线输入使用默认值",
            Math.Abs(fallbackValues["formant.F3"] - 1234) < 1e-9);

        // Field decompose reads the selected field from the voicebank bundle.
        var fieldGraph = new ParameterNodeGraph();
        var data = fieldGraph.Add(NodeKind.VoicebankData, 0, 0);
        var decompose = fieldGraph.Add(NodeKind.FieldDecompose, 200, 0);
        decompose.Field = "formant.F2";
        var fieldBreath = fieldGraph.Add(NodeKind.BreathParameters, 400, 0);
        var fieldOutput = fieldGraph.Add(NodeKind.ParameterOutput, 600, 0);
        fieldGraph.Connect(data.Id, 0, decompose.Id, 0);
        fieldGraph.Connect(decompose.Id, 0, fieldBreath.Id, 3);
        fieldGraph.Connect(fieldBreath.Id, 0, fieldOutput.Id, ParameterNodeGraph.BreathSocket);
        var fieldValues = new NodeGraphEvaluator(fieldGraph, Globals("i"), profile, key => 1.0)
            .EvaluateOutputs();
        Check("节点图：字段分解输出声库字段",
            Math.Abs(fieldValues["breathGain"] - profile.Resolve("i", string.Empty)[1]) < 1e-9,
            fieldValues["breathGain"].ToString("F1"));

        // Bundle sockets only accept a matching bundle; scalars cannot be plugged into the output.
        var typed = new ParameterNodeGraph();
        var typedNumber = typed.Add(NodeKind.Number, 0, 0);
        var typedOutput = typed.Add(NodeKind.ParameterOutput, 300, 0);
        var typedData = typed.Add(NodeKind.VoicebankData, 0, 200);
        Check("节点图：插口类型不匹配时拒绝连线",
            !typed.Connect(typedNumber.Id, 0, typedOutput.Id, ParameterNodeGraph.BreathSocket)
            && !typed.Connect(typedData.Id, 0, typedOutput.Id, ParameterNodeGraph.PositionSocket));

        // Legacy graphs used one output node per key; migration folds them into the summary sockets.
        var legacyGraph = new ParameterNodeGraph();
        var legacyVowel = legacyGraph.Add(NodeKind.VowelManager, 0, 0);
        legacyVowel.FormantIndex = 1;
        var legacyOutput = legacyGraph.Add(NodeKind.ParameterOutput, 300, 0);
        legacyOutput.Text = "formant.F2";
        legacyGraph.Links.Add(new NodeLink
        {
            FromNode = legacyVowel.Id, FromSocket = 0, ToNode = legacyOutput.Id, ToSocket = 0,
        });
        var migrated = legacyGraph.MigrateLegacyOutputs();
        Check("节点图：旧单键输出迁移为汇总节点",
            migrated && legacyGraph.OutputNode() is not null
            && legacyGraph.GroupFor("formant.F2") is not null
            && legacyGraph.Nodes.Count(n => n.Kind == NodeKind.ParameterOutput) == 1
            && Math.Abs(new NodeGraphEvaluator(legacyGraph, Globals(), profile,
                key => ParameterKeys.Get(key).Default).EvaluateOutputs()["formant.F2"]
                - ParameterKeys.Get("formant.F2").Default) < 1e-9);

        var overlay = new ParameterNodeGraph();
        var overlayOutput = overlay.Add(NodeKind.ParameterOutput, 0, 0);
        var overlayBreath = overlay.Add(NodeKind.BreathParameters, 0, 200);
        overlay.Connect(overlayBreath.Id, 0, overlayOutput.Id, ParameterNodeGraph.BreathSocket);
        var shared = new Dictionary<string, double>(StringComparer.Ordinal) { ["breathGain"] = 2.0 };
        var overlayValues = new NodeGraphEvaluator(overlay, Globals(), profile,
            key => 1.0, key => shared.TryGetValue(key, out var value) ? value : 1.0)
            .EvaluateOutputs();
        Check("节点图：歌手叠加图未连线时继承共享值",
            overlayValues.TryGetValue("breathGain", out var inherited) && Math.Abs(inherited - 2.0) < 1e-9);
    }

    private static FrameGlobals Globals(string vowel = "a") =>
        new(0, 1, 0, 440, 9, vowel, string.Empty, 0, 1, 0);

    // ------------------------------------------------------------------
    // 2c. External script installation (drag & drop)
    // ------------------------------------------------------------------
    private static void TestNodeScriptInstaller()
    {
        var root = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "install_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "src");
        var other = Path.Combine(source, "other");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(other);

        try
        {
            var first = Path.Combine(source, "mix.py");
            File.WriteAllText(first, "def compute(values):\n    return values[0]\n");

            var installed = NodeScriptInstaller.Install(first, root);
            Check("脚本安装：复制到 scripts/node_scripts",
                string.Equals(installed,
                    Path.Combine(root, "scripts", NodeScriptInstaller.FolderName, "mix.py"),
                    StringComparison.OrdinalIgnoreCase)
                && File.Exists(installed));

            var again = NodeScriptInstaller.Install(first, root);
            Check("脚本安装：相同内容不重复复制", string.Equals(again, installed, StringComparison.OrdinalIgnoreCase));

            var conflict = Path.Combine(other, "mix.py");
            File.WriteAllText(conflict, "def compute(values):\n    return values[1]\n");
            var renamed = NodeScriptInstaller.Install(conflict, root);
            Check("脚本安装：同名不同内容自动改名",
                !string.Equals(renamed, installed, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(renamed) == "mix_2.py"
                && File.Exists(renamed));

            var text = Path.Combine(source, "notes.txt");
            File.WriteAllText(text, "x");
            var rejected = false;
            try
            {
                NodeScriptInstaller.Install(text, root);
            }
            catch (StageException)
            {
                rejected = true;
            }
            Check("脚本安装：拒绝非 .py 文件", rejected);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
            catch
            {
                // temp cleanup is best effort
            }
        }
    }


    private static void TestNodeScriptSandbox()
    {
        var definition = NodeCatalog.Get(NodeKind.Script);
        Check("外部脚本节点：五个输入一个输出",
            definition.Inputs.Length == PythonNodeSandbox.InputCount
            && definition.Outputs.Length == 1
            && definition.Outputs[0].Type == SocketType.Scalar);
        Check("外部脚本节点：归类为脚本",
            definition.Category == NodeCatalog.CategoryScript
            && NodeCatalog.All.Any(d => d.Kind == NodeKind.Script));
        Check("外部脚本节点：附带平均示例脚本",
            !string.IsNullOrWhiteSpace(PythonNodeSandbox.SampleAveragePath)
            && File.Exists(PythonNodeSandbox.SampleAveragePath),
            PythonNodeSandbox.SampleAveragePath);

        var options = EngineOptions.Discover();
        Check("外部脚本：封存目录位于 vocal_lib 同级",
            string.Equals(Path.GetFullPath(NodeScriptQuarantine.DefaultRoot),
                Path.GetFullPath(Path.Combine(options.RepositoryRoot, "quarantine")),
                StringComparison.OrdinalIgnoreCase),
            NodeScriptQuarantine.DefaultRoot);
        var root = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "scripts_" + Guid.NewGuid().ToString("N"));
        var quarantine = Path.Combine(root, "quarantine");
        Directory.CreateDirectory(root);

        PythonNodeSandbox.Configure(options.PythonPath, options.RepositoryRoot);
        NodeScriptQuarantine.Configure(quarantine);

        var sealedEvents = new List<PythonNodeSandbox.SealedScript>();
        void OnSealed(PythonNodeSandbox.SealedScript sealedScript) => sealedEvents.Add(sealedScript);
        PythonNodeSandbox.ScriptSealed += OnSealed;

        try
        {
            var profile = VoicebankFormantProfile.Load(null);

            // The averaging sample runs end to end through the node graph.
            var average = Path.Combine(root, "average.py");
            File.WriteAllText(average,
                "def compute(values):\n    return sum(values) / len(values)\n");
            var graph = new ParameterNodeGraph();
            var script = graph.Add(NodeKind.Script, 200, 0);
            script.ScriptPath = average;
            for (var i = 0; i < PythonNodeSandbox.InputCount; i++)
                script.SetInputDefault(i, (i + 1) * 2);
            var breath = graph.Add(NodeKind.BreathParameters, 400, 0);
            var output = graph.Add(NodeKind.ParameterOutput, 600, 0);
            graph.Connect(script.Id, 0, breath.Id, 3);
            graph.Connect(breath.Id, 0, output.Id, ParameterNodeGraph.BreathSocket);

            var values = new NodeGraphEvaluator(graph, Globals(), profile, key => 0).EvaluateOutputs();
            Check("外部脚本节点：五值输入取平均",
                values.TryGetValue("breathGain", out var mean) && Math.Abs(mean - 6) < 1e-9,
                values.TryGetValue("breathGain", out var got) ? got.ToString("F3") : "缺少输出");

            var sustained = true;
            for (var i = 0; i < 50; i++)
            {
                var actual = PythonNodeSandbox.Evaluate(average, [i, i + 1, i + 2, i + 3, i + 4]);
                if (Math.Abs(actual - (i + 2)) > 1e-9)
                {
                    sustained = false;
                    break;
                }
            }
            Check("外部脚本：连续调用保持稳定", sustained);

            // Importing anything is privilege escalation: rejected, compressed and sealed.
            var violating = Path.Combine(root, "violating.py");
            File.WriteAllText(violating,
                "import os\n\ndef compute(values):\n    return os.getpid()\n");
            var rejected = false;
            try
            {
                PythonNodeSandbox.Evaluate(violating, [1, 2, 3, 4, 5]);
            }
            catch (StageException)
            {
                rejected = true;
            }
            Check("外部脚本：越权操作被拒绝", rejected);
            Check("外部脚本：越权脚本已压缩封存",
                Directory.Exists(quarantine) && Directory.GetFiles(quarantine, "*.zip").Length == 1,
                Directory.Exists(quarantine) ? Directory.GetFiles(quarantine).Length.ToString() : "无封存目录");
            Check("外部脚本：封存事件已通知界面",
                sealedEvents.Count == 1
                && sealedEvents[0].ScriptPath == violating
                && !string.IsNullOrWhiteSpace(sealedEvents[0].Archive));

            var blocked = false;
            try
            {
                PythonNodeSandbox.Evaluate(violating, [1, 2, 3, 4, 5]);
            }
            catch (StageException ex)
            {
                blocked = ex.Message.Contains("封存", StringComparison.Ordinal);
            }
            Check("外部脚本：封存后拒绝再次执行", blocked);

            // A plain script error is reported but is not an escalation and must not be sealed.
            var failing = Path.Combine(root, "failing.py");
            File.WriteAllText(failing,
                "def compute(values):\n    return values[0] / 0\n");
            var failed = false;
            try
            {
                PythonNodeSandbox.Evaluate(failing, [1, 2, 3, 4, 5]);
            }
            catch (StageException)
            {
                failed = true;
            }
            Check("外部脚本：普通异常只报错不封存",
                failed && Directory.GetFiles(quarantine, "*.zip").Length == 1);

            // Classic object-graph escape (.__subclasses__) must be rejected and sealed as well.
            var escape = Path.Combine(root, "escape.py");
            File.WriteAllText(escape,
                "def compute(values):\n"
                + "    return float(len(().__class__.__base__.__subclasses__()))\n");
            var escapeRejected = false;
            try
            {
                PythonNodeSandbox.Evaluate(escape, [1, 2, 3, 4, 5]);
            }
            catch (StageException)
            {
                escapeRejected = true;
            }
            Check("外部脚本：对象图逃逸被拒绝并封存",
                escapeRejected && Directory.GetFiles(quarantine, "*.zip").Length == 2);
        }
        finally
        {
            PythonNodeSandbox.ScriptSealed -= OnSealed;
            PythonNodeSandbox.Reset();
            PythonNodeSandbox.Configure(options.PythonPath, options.RepositoryRoot);
            NodeScriptQuarantine.Configure(NodeScriptQuarantine.DefaultRoot);
            try
            {
                foreach (var file in Directory.GetFiles(quarantine))
                    File.SetAttributes(file, FileAttributes.Normal);
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
            catch
            {
                // temp cleanup is best effort
            }
        }
    }

    // ------------------------------------------------------------------
    // 3. User dictionary
    // ------------------------------------------------------------------
    private static void TestDictionary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "dict");
        Directory.CreateDirectory(dir);
        WriteSineWav(Path.Combine(dir, "a.wav"), 44100, 0.2, 440, 0.2);
        WriteSineWav(Path.Combine(dir, "b.wav"), 44100, 0.2, 660, 0.2);

        var dictionary = new UserDictionary
        {
            Name = "自检字典",
            DefaultSrcPitch = "D4",
            Entries =
            [
                new DictionaryEntry
                {
                    Text = "きゃ",
                    DefaultBeats = 2,
                    Parts =
                    [
                        new DictionaryPart { Audio = "a.wav", Weight = 1, KeepUnvoicedHead = true },
                        new DictionaryPart { Audio = "b.wav", Weight = 1, PitchOffset = 12, Transition = 4 },
                    ],
                },
            ],
        };

        var json = DictionaryJson.Serialize(dictionary);
        var back = DictionaryJson.Deserialize(json);

        Check("字典 JSON 往返：名称与条目", back.Name == "自检字典" && back.Entries.Count == 1);
        Check("字典 JSON 使用 camelCase", json.Contains("\"defaultBeats\"") && json.Contains("\"pitchOffset\""));
        Check("字典 JSON 保留 unicode 文本", json.Contains("\"きゃ\""));
        Check("字典结构校验通过", dictionary.Validate().Count == 0, string.Join("; ", dictionary.Validate()));

        var segments = DictionaryResolver.Resolve(back.Entries[0], dir, null, 3, 2, "G4", back.DefaultSrcPitch);
        Check("字典解析：段数等于组合数", segments.Count == 2);
        Check("字典解析：按权重分配拍长",
            Math.Abs(segments[0].BeatStart - 3) < 1e-9
            && Math.Abs(segments[0].BeatEnd - 4) < 1e-9
            && Math.Abs(segments[1].BeatEnd - 5) < 1e-9,
            $"{segments[0].BeatStart:0.##}-{segments[0].BeatEnd:0.##} / {segments[1].BeatStart:0.##}-{segments[1].BeatEnd:0.##}");
        Check("字典解析：音高偏移叠加",
            segments[0].DstPitch == "G4" && segments[1].DstPitch == "G5",
            $"{segments[0].DstPitch} / {segments[1].DstPitch}");
        Check("字典解析：相对音频路径已定位",
            File.Exists(segments[0].Audio)
            && segments[0].Audio.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase),
            segments[0].Audio);
        Check("字典解析：首段 transition 归零", segments[0].Transition == 0 && segments[1].Transition == 4);
        Check("字典解析：保留清音头", segments[0].KeepUnvoicedHead);

        var matches = DictionaryResolver.Split(back, "きゃ きゃ、");
        Check("字典分解：按最长匹配逐条拆开并跳过空白/标点",
            matches.Count == 2 && matches.All(m => m.Entry.Text == "きゃ"),
            string.Join(" | ", matches.Select(m => m.Text)));

        var longest = DictionaryResolver.Split(DefaultDictionary.Create(), "私君");
        Check("字典分解：汉字条目按最长匹配优先",
            longest.Count == 2 && longest[0].Text == "私" && longest[1].Text == "君",
            string.Join(" | ", longest.Select(m => m.Text)));

        var tokens = DictionaryResolver.Tokenize(back, "きゃ きゃ、");
        Check("歌词分行：每个音素一个 token，空白为休止",
            tokens.Count == 5
            && tokens[0].Start == 0 && tokens[1].Start == 0
            && tokens[2].IsRest && tokens[2].Start == 2
            && !tokens[3].IsRest && tokens[3].Start == 3,
            string.Join(" | ", tokens.Select(t => t.IsRest ? "休止" : t.Text)));

        var missing = new DictionaryEntry
        {
            Text = "x",
            Parts = [new DictionaryPart { Audio = "nope.wav" }],
        };
        var threw = false;
        try
        {
            DictionaryResolver.Resolve(missing, dir, null, 1, 1, "G4");
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Check("字典解析：音频缺失时报告错误", threw);

        var samplePath = Path.Combine(EngineOptions.Discover().RepositoryRoot, "ui", "user-dictionary.json");
        if (!File.Exists(samplePath))
        {
            Check("示例字典存在", false, samplePath);
            return;
        }

        var sample = DictionaryJson.Load(samplePath);
        Check("示例字典可读取", sample.Entries.Count > 0, $"{sample.Entries.Count} 条");
        Check("示例字典结构合法", sample.Validate().Count == 0, string.Join("; ", sample.Validate()));

        var libraryRoot = LoadOptions().LibraryRoot;
        var resolved = DictionaryResolver.Resolve(
            sample.Entries[0], Path.GetDirectoryName(samplePath), libraryRoot, 1, 1, "G4", sample.DefaultSrcPitch);
        Check("示例字典音频可在声库中定位", resolved.Count == sample.Entries[0].Parts.Count,
            resolved.FirstOrDefault()?.Audio ?? "（无）");
    }

    // ------------------------------------------------------------------
    // 4. Lyric object model: word/unit parsing, object diff, rests, persistence
    // ------------------------------------------------------------------
    private static void TestLyricPhrase()
    {
        var dir = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "lyric");
        Directory.CreateDirectory(dir);
        WriteSineWav(Path.Combine(dir, "a.wav"), 44100, 0.2, 440, 0.2);
        WriteSineWav(Path.Combine(dir, "b.wav"), 44100, 0.2, 660, 0.2);

        var dictionary = new UserDictionary
        {
            Name = "歌词自检字典",
            DefaultSrcPitch = "D4",
            Entries =
            [
                new DictionaryEntry
                {
                    Text = "きゃ",
                    Parts =
                    [
                        new DictionaryPart { Audio = "a.wav" },
                        new DictionaryPart { Audio = "b.wav" },
                    ],
                },
                new DictionaryEntry { Text = "あ", Parts = [new DictionaryPart { Audio = "a.wav" }] },
                new DictionaryEntry { Text = "い", Parts = [new DictionaryPart { Audio = "b.wav" }] },
                new DictionaryEntry { Text = "え", Parts = [new DictionaryPart { Audio = "a.wav" }] },
            ],
        };

        var parsed = LyricPhraseParser.Parse(dictionary, "きゃ あ", dir, null);
        Check("歌词解析：词→发音单位两级结构",
            parsed.Words.Count == 3
            && parsed.Words[0].Units.Count == 2
            && parsed.Words[1].Units.Count == 1
            && parsed.Words[2].Units.Count == 1,
            $"{parsed.Words.Count} 词 / {string.Join(",", parsed.Words.Select(w => w.Units.Count))} 单位");
        Check("歌词解析：音块已定位到音频",
            parsed.Words[0].Units.All(u => !u.IsRest && File.Exists(u.Audio)));
        Check("歌词解析：空白成为休止词",
            parsed.Words[1].IsRest && parsed.Words[1].Projection == " ");

        var lyric = new LyricDocument();
        var phrase = lyric.Phrase;
        var applied = LyricPhraseComposer.Apply(
            phrase, parsed.Words, lyric, 1.0, 0, "D4");
        Check("歌词应用：每个发音单位生成一个音块",
            lyric.Segments.Count == 3 && applied.Added == 3 && applied.Reused == 0,
            $"{lyric.Segments.Count} 段 / 新增 {applied.Added}");
        Check("歌词应用：拍位按单位依次排开（休止也占拍）",
            Math.Abs(lyric.Segments[0].BeatStart - 1) < 1e-9
            && Math.Abs(lyric.Segments[1].BeatStart - 2) < 1e-9
            && Math.Abs(lyric.Segments[2].BeatStart - 4) < 1e-9
            && Math.Abs(phrase.Words[1].BeatStart - 3) < 1e-9,
            string.Join(", ", lyric.Segments.Select(s => s.BeatStart)));
        Check("文本投影：原歌词", phrase.Text == "きゃ あ", phrase.Text);
        Check("对象真值：单位已绑定音块",
            phrase.Words[0].Units.All(u => u.SegmentId is not null)
            && phrase.Words[2].Units[0].SegmentId == lyric.Segments[2].Id);

        var firstUnitSegment = phrase.Words[0].Units[0].SegmentId;

        // Full re-parse + object diff: "あ" is replaced by "い" while "きゃ" and the space keep their melody.
        var reparsed = LyricPhraseParser.Parse(dictionary, "きゃ い", dir, null);
        var diff = LyricPhraseComposer.Apply(phrase, reparsed.Words, lyric, 1.0, 0, "D4");
        Check("歌词 diff：相同词复用旋律",
            phrase.Words[0].Units[0].SegmentId == firstUnitSegment
            && Math.Abs(phrase.Words[0].BeatStart - 1) < 1e-9);
        Check("歌词 diff：替换词与移除旧词计数",
            diff.Reused == 2 && diff.Added == 1 && diff.Removed == 1,
            $"reuse={diff.Reused} add={diff.Added} remove={diff.Removed}");
        Check("歌词 diff：新词接在上一词之后",
            phrase.Text == "きゃ い"
            && Math.Abs(phrase.Words[2].BeatStart - 5) < 1e-9
            && Math.Abs(phrase.Words[2].BeatEnd - 6) < 1e-9,
            $"{phrase.Text} / {phrase.Words[2].BeatStart}-{phrase.Words[2].BeatEnd}");
        Check("歌词 diff：旧词音块已移除", lyric.Segments.Count == 3);

        // Changing a syllable in the middle keeps the melody of the slot it replaces, in order.
        var melodyLyric = new LyricDocument();
        var melodyPhrase = melodyLyric.Phrase;
        LyricPhraseComposer.Apply(melodyPhrase,
            LyricPhraseParser.Parse(dictionary, "あいあ", dir, null).Words,
            melodyLyric, 1.0, 0, "D4");
        melodyLyric.Segments[0].DstPitch = "G4";
        melodyLyric.Segments[1].DstPitch = "A4";
        melodyLyric.Segments[2].DstPitch = "E4";
        var melodyIds = melodyLyric.Segments.Select(s => s.Id).ToList();

        var melodyDiff = LyricPhraseComposer.Apply(melodyPhrase,
            LyricPhraseParser.Parse(dictionary, "あえあ", dir, null).Words,
            melodyLyric, 1.0, 0, "D4");
        Check("歌词应用：替换音节保留原旋律音高与音块",
            melodyLyric.Segments.Count == 3
            && melodyLyric.Segments.Select(s => s.DstPitch).SequenceEqual(["G4", "A4", "E4"])
            && melodyLyric.Segments.Select(s => s.Id).SequenceEqual(melodyIds),
            string.Join(",", melodyLyric.Segments.Select(s => s.DstPitch)));
        Check("歌词应用：等数量时只换歌词、不动音块",
            melodyPhrase.Text == "あえあ"
            && melodyDiff.Reused == 3 && melodyDiff.Added == 0 && melodyDiff.Removed == 0
            && melodyLyric.Segments.Select(s => s.BeatStart).SequenceEqual([1.0, 2.0, 3.0]),
            $"{melodyPhrase.Text} / reuse={melodyDiff.Reused} add={melodyDiff.Added} remove={melodyDiff.Removed}");

        // Equal counts must also keep lyric order identical to the note order, whatever the syllables are.
        var reordered = LyricPhraseComposer.Apply(melodyPhrase,
            LyricPhraseParser.Parse(dictionary, "ああえ", dir, null).Words,
            melodyLyric, 1.0, 0, "D4");
        Check("歌词应用：等数量时歌词顺序与音块顺序一致",
            melodyPhrase.Text == "ああえ"
            && melodyLyric.Segments.Select(s => s.DstPitch).SequenceEqual(["G4", "A4", "E4"])
            && melodyLyric.Segments.Select(s => s.LyricOverride).SequenceEqual(["あ", "あ", "え"])
            && reordered.Reused == 3 && reordered.Added == 0 && reordered.Removed == 0,
            $"{melodyPhrase.Text} / {string.Join(",", melodyLyric.Segments.Select(s => s.LyricOverride))}");

        // Piano-roll edits sync back into the lyric objects.
        var syncedLyric = new LyricDocument();
        var syncedPhrase = syncedLyric.Phrase;
        LyricPhraseComposer.Apply(syncedPhrase,
            LyricPhraseParser.Parse(dictionary, "きゃ あ", dir, null).Words,
            syncedLyric, 1.0, 0, "D4");

        var movedSegment = syncedLyric.Segments[0];
        movedSegment.BeatStart += 0.5;
        movedSegment.BeatEnd += 0.5;
        var moveChanges = LyricPhraseComposer.SyncWithSegments(syncedPhrase, syncedLyric);
        Check("音轨→歌词：移动音块同步单位拍位",
            moveChanges > 0
            && Math.Abs(syncedPhrase.Words[0].Units[0].BeatStart - movedSegment.BeatStart) < 1e-9);

        movedSegment.LyricOverride = "か";
        LyricPhraseComposer.SyncWithSegments(syncedPhrase, syncedLyric);
        Check("音轨→歌词：音块歌词同步到歌词栏",
            syncedPhrase.Words[0].Units[0].Text == "か",
            syncedPhrase.Words[0].Units[0].Text);

        var addedSegment = new VoiceSegment
        {
            Audio = "a.wav", SrcPitch = "D4", DstPitch = "D4", BeatStart = 10, BeatEnd = 11,
        };
        syncedLyric.Segments.Add(addedSegment);
        var addChanges = LyricPhraseComposer.SyncWithSegments(syncedPhrase, syncedLyric);
        Check("音轨→歌词：新增音块自动出现占位词",
            addChanges > 0 && syncedPhrase.Words.Any(w =>
                w.Units.Any(u => u.SegmentId == addedSegment.Id)));

        var unitsBefore = syncedPhrase.Words.SelectMany(w => w.Units).Count();
        syncedLyric.Segments.Remove(addedSegment);
        var deleteChanges = LyricPhraseComposer.SyncWithSegments(syncedPhrase, syncedLyric);
        Check("音轨→歌词：删除音块后歌词单位消失",
            deleteChanges > 0
            && !syncedPhrase.Words.Any(w => w.Units.Any(u => u.SegmentId == addedSegment.Id))
            && syncedPhrase.Words.SelectMany(w => w.Units).Count() == unitsBefore - 1,
            $"{syncedPhrase.Words.SelectMany(w => w.Units).Count()} 单位");

        // Deleting a rest word pulls the following words left.
        var restWord = phrase.Words[1];
        var restLength = restWord.BeatEnd - restWord.BeatStart;
        var followingStart = phrase.Words[2].BeatStart;
        LyricPhraseComposer.RemoveWord(phrase, restWord, lyric, pullFollowing: true);
        Check("删除休止：后续单位前移",
            phrase.Text == "きゃい"
            && Math.Abs(phrase.Words[1].BeatStart - (followingStart - restLength)) < 1e-9,
            $"{phrase.Text} / {phrase.Words[1].BeatStart}");

        // Deleting a real word mutes every pronunciation unit into a same-length rest.
        var wordToMute = phrase.Words[0];
        var muteStart = wordToMute.BeatStart;
        var muteEnd = wordToMute.BeatEnd;
        LyricPhraseComposer.MuteWord(phrase, wordToMute, lyric);
        Check("删除歌词：整词发音单位变为同长休止",
            wordToMute.IsRest && wordToMute.Units.Count == 2
            && Math.Abs(wordToMute.BeatStart - muteStart) < 1e-9
            && Math.Abs(wordToMute.BeatEnd - muteEnd) < 1e-9);
        Check("删除歌词：音块移除，文本投影为空格",
            lyric.Segments.Count == 1
            && phrase.Text == "  " + phrase.Words[1].Surface,
            phrase.Text);
        Check("删除歌词：原字符仍保留在单位上",
            wordToMute.Units.All(u => u.Text == "きゃ" && u.Display == "休止"));

        // Unmatched characters become rests but keep their original character for the detail tooltip.
        var unmatched = LyricPhraseParser.Parse(dictionary, "ん", dir, null);
        Check("歌词解析：字典未匹配字符记录为休止",
            unmatched.Words.Count == 1 && unmatched.Unmatched.Count == 1
            && unmatched.Words[0].IsRest && unmatched.Words[0].Units[0].Text == "ん");
        Check("歌词解析：缺音频记录为休止",
            LyricPhraseParser.Parse(
                new UserDictionary
                {
                    Name = "缺音频",
                    Entries = [new DictionaryEntry { Text = "x", Parts = [new DictionaryPart { Audio = "nope.wav" }] }],
                },
                "x", dir, null).MissingAudio.Count == 1);

        // Persistence: the phrase is part of the lyric data-block and survives save/load, segment ids included.
        var project = new ProjectDocument { Name = "歌词持久化", Lyrics = [lyric] };
        var json = ProjectJson.Serialize(project);
        var loaded = ProjectJson.Deserialize(json);
        Check("歌词持久化：JSON 往返保留词与单位",
            loaded.Lyrics[0].Phrase.Words.Count == phrase.Words.Count
            && loaded.Lyrics[0].Phrase.Text == phrase.Text,
            loaded.Lyrics[0].Phrase.Text);
        Check("歌词持久化：休止与音块身份保留",
            loaded.Lyrics[0].Phrase.Words[0].IsRest
            && loaded.Lyrics[0].Phrase.Words[0].Units[0].Text == "きゃ"
            && loaded.Lyrics[0].Phrase.Words[1].Units[0].SegmentId == phrase.Words[1].Units[0].SegmentId);

        // Old data without a lyric phrase rebuilds it from the score segments.
        var legacyLyric = new LyricDocument
        {
            Segments =
            [
                new VoiceSegment { Audio = "x.wav", BeatStart = 1, BeatEnd = 2, LyricOverride = "あ" },
                new VoiceSegment { Audio = "y.wav", BeatStart = 2, BeatEnd = 3, LyricOverride = "い" },
            ],
        };
        var legacy = ProjectJson.Deserialize(
            ProjectJson.Serialize(new ProjectDocument { Lyrics = [legacyLyric] }).Replace(
                "\"phrase\": {", "\"phraseDisabled\": {", StringComparison.Ordinal));
        Check("旧数据：无歌词对象时按段重建",
            legacy.Lyrics[0].Phrase.Words.Count == 2
            && legacy.Lyrics[0].Phrase.Text == "あい",
            legacy.Lyrics[0].Phrase.Text);

        // Legacy projects may contain stacked segments; loading must push them apart (no overlaps allowed).
        var stackedLyric = new LyricDocument
        {
            Segments =
            [
                new VoiceSegment { Audio = "x.wav", BeatStart = 1, BeatEnd = 3 },
                new VoiceSegment { Audio = "y.wav", BeatStart = 2, BeatEnd = 4 },
            ],
        };
        var normalized = ProjectJson.Deserialize(
            ProjectJson.Serialize(new ProjectDocument { Lyrics = [stackedLyric] })).Lyrics[0];
        Check("旧数据：载入时消除重叠发音段",
            SegmentLayout.Overlaps(normalized).Count == 0
            && Math.Abs(normalized.Segments[1].BeatStart - 3) < 1e-9,
            string.Join("; ", normalized.Segments.Select(s => $"{s.BeatStart:0.##}-{s.BeatEnd:0.##}")));
    }

    // ------------------------------------------------------------------
    // 4b. UTAU .ust import
    // ------------------------------------------------------------------
    private static void TestUstImport()
    {
        const string ust = """
            [#VERSION]
            UST Version1.2
            [#SETTING]
            Tempo=120.00
            [#PREV]
            Length=960
            Lyric=さ
            NoteNum=72
            [#0000]
            Length=480
            Lyric=あ
            NoteNum=60
            [#0001]
            Length=240
            Lyric=-
            NoteNum=67
            [#NEXT]
            Length=480
            Lyric=か
            NoteNum=67
            [#TRACKEND]
            """;

        var result = UstLyricImporter.Parse(ust, "UST 自检");
        Check("UST：[#PREV]/[#NEXT] 不是音符",
            result.NoteCount == 1 && result.RestCount == 0,
            $"{result.NoteCount} 个音符 / {result.RestCount} 个休止");
        Check("UST：连音符 \"-\" 延长前一个音",
            result.Lyric.Segments.Count == 1
            && Math.Abs(result.Lyric.Segments[0].BeatStart - 1) < 1e-9
            && Math.Abs(result.Lyric.Segments[0].BeatEnd - 2.5) < 1e-9,
            string.Join(",", result.Lyric.Segments.Select(s => $"{s.BeatStart:0.##}-{s.BeatEnd:0.##}")));
        Check("UST：连音符不改变音高，也不猜测元音",
            result.Lyric.Segments[0].DstPitch == "C4"
            && string.IsNullOrEmpty(result.Lyric.Segments[0].Vowel)
            && string.IsNullOrEmpty(result.Lyric.Phrase.Words[0].Units[0].Vowel)
            && result.Lyric.Phrase.Text == "あ",
            $"{result.Lyric.Segments[0].DstPitch} / \"{result.Lyric.Segments[0].Vowel}\" / {result.Lyric.Phrase.Text}");

        var held = UstLyricImporter.Parse(
            "[#0000]\nLength=480\nLyric=あ\nNoteNum=60\n[#0001]\nLength=480\nLyric=い\nNoteNum=62\n[#TRACKEND]\n",
            "硬链接");
        var heldRaster = held.Lyric.PitchRaster;
        var boundary = held.Lyric.BuildRenderPitchLine().Where(p => Math.Abs(p.Beat - 2) < 1e-6).ToList();
        Check("UST：PIT 线默认硬链接（音符内保持自身音高）",
            held.Lyric.HasPitchRaster
            && Math.Abs((heldRaster!.ValueAt(1.5) ?? double.NaN) - 0) < 1e-6
            && Math.Abs((heldRaster.ValueAt(2.5) ?? double.NaN) - 2) < 1e-6,
            $"1.5→{heldRaster?.ValueAt(1.5)} 2.5→{heldRaster?.ValueAt(2.5)}");
        Check("UST：PIT 线在音符边界瞬时切换",
            boundary.Count == 2
            && !string.Equals(boundary[0].Pitch, boundary[1].Pitch, StringComparison.Ordinal),
            string.Join(",", boundary.Select(p => $"{p.Beat:0.###}:{p.Pitch}")));

        // Committing the lyric text must reuse the imported words even though the import has no sample
        // paths yet; otherwise every word is replaced and the melody drops to the default pitch.
        var edited = UstLyricImporter.Parse(
            "[#0000]\nLength=480\nLyric=あ\nNoteNum=60\n[#0001]\nLength=480\nLyric=い\nNoteNum=64\n[#TRACKEND]\n",
            "编辑").Lyric;
        var parsedWords = new List<LyricWord>
        {
            new() { Surface = "あ", Units = [new LyricUnit { Text = "あ", Audio = @"C:\vb\_あ.wav", Display = "あ" }] },
            new() { Surface = "い", Units = [new LyricUnit { Text = "い", Audio = @"C:\vb\_い.wav", Display = "い" }] },
        };
        var editedApply = LyricPhraseComposer.Apply(edited.Phrase, parsedWords, edited, 1.0, 0, "D4");
        Check("UST：提交歌词时保留导入的旋律",
            editedApply.Reused == 2 && editedApply.Added == 0
            && edited.Segments.Select(s => s.DstPitch).SequenceEqual(["C4", "E4"])
            && Math.Abs((edited.PitchRaster?.ValueAt(1.5) ?? double.NaN) - 0) < 1e-6
            && Math.Abs((edited.PitchRaster?.ValueAt(2.5) ?? double.NaN) - 4) < 1e-6,
            $"reused={editedApply.Reused} added={editedApply.Added} pitches={string.Join(",", edited.Segments.Select(s => s.DstPitch))}");

        try
        {
            UstLyricImporter.Parse("[#0000]\nLength=-480\nLyric=あ\nNoteNum=60\n[#TRACKEND]\n", "负长度");
            Check("UST：负长度报告错误", false);
        }
        catch (InvalidDataException ex)
        {
            Check("UST：负长度报告错误", ex.Message.Contains("Length"), ex.Message);
        }

        try
        {
            UstLyricImporter.Parse("[#0000]\nLength=480\nLyric=-\nNoteNum=60\n[#TRACKEND]\n", "孤立连音");
            Check("UST：孤立连音符报告错误", false);
        }
        catch (InvalidDataException ex)
        {
            Check("UST：孤立连音符报告错误", ex.Message.Contains("连音符"), ex.Message);
        }

        // Encodings: Japanese UTAU saves Shift-JIS, Chinese UTAU saves GBK, and some editors drop
        // the UTF-16 BOM. All three must decode to readable lyrics and real notes.
        var dir = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest");
        Directory.CreateDirectory(dir);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var sjisPath = Path.Combine(dir, "ust-sjis.ust");
        File.WriteAllBytes(sjisPath,
            Encoding.GetEncoding(932).GetBytes("[#0000]\nLength=480\nLyric=さくら\nNoteNum=60\n[#TRACKEND]\n"));
        var sjis = UstLyricImporter.ImportFile(sjisPath);
        Check("UST：Shift-JIS 歌词按日文解码", sjis.Lyric.Phrase.Text == "さくら", sjis.Lyric.Phrase.Text);

        var gbkPath = Path.Combine(dir, "ust-gbk.ust");
        File.WriteAllBytes(gbkPath,
            Encoding.GetEncoding(936).GetBytes("[#0000]\nLength=480\nLyric=你好\nNoteNum=60\n[#TRACKEND]\n"));
        var gbk = UstLyricImporter.ImportFile(gbkPath);
        Check("UST：GBK 歌词按中文解码", gbk.Lyric.Phrase.Text == "你好", gbk.Lyric.Phrase.Text);

        var utf16Path = Path.Combine(dir, "ust-utf16-nobom.ust");
        File.WriteAllBytes(utf16Path,
            Encoding.Unicode.GetBytes("[#0000]\nLength=480\nLyric=あ\nNoteNum=60\n[#TRACKEND]\n"));
        var utf16 = UstLyricImporter.ImportFile(utf16Path);
        Check("UST：无 BOM 的 UTF-16 仍能导入",
            utf16.NoteCount == 1 && utf16.Lyric.Phrase.Text == "あ",
            $"{utf16.NoteCount} 个音符 / \"{utf16.Lyric.Phrase.Text}\"");
    }

    // ------------------------------------------------------------------
    // 5. WAV reading
    // ------------------------------------------------------------------
    private static void TestWaveform()
    {
        var dir = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest");
        Directory.CreateDirectory(dir);
        var wav = Path.Combine(dir, "tone.wav");
        WriteSineWav(wav, 44100, 0.5, 440, 0.5);

        var info = WavReader.ReadInfo(wav);
        Check("WAV 时长 ≈ 0.5s", Math.Abs(info.DurationSeconds - 0.5) < 0.01, info.DurationSeconds.ToString("F3"));
        Check("WAV 采样率 44100", info.SampleRate == 44100);
        Check("WAV 声道 2", info.Channels == 2);

        var peaks = WavReader.ReadPeaks(wav, 256);
        Check("波形桶数 256", peaks.BucketCount == 256);
        Check("波形峰值 ≈ 0.5", Math.Abs(peaks.PeakAmplitude - 0.5) < 0.02,
            peaks.PeakAmplitude.ToString("F3"));

        var provider = new WaveformProvider();
        var a = provider.Read(wav, 128);
        var b = provider.Read(wav, 128);
        Check("波形缓存返回同一实例", ReferenceEquals(a, b));

        // Track mixer: the selected tracks are rendered to one shared timeline and summed into one WAV.
        var trackA = Path.Combine(dir, "track_a.wav");
        var trackB = Path.Combine(dir, "track_b.wav");
        WriteMonoSineWav(trackA, 44100, 0.2, 440, 0.3);
        WriteMonoSineWav(trackB, 44100, 0.4, 440, 0.4);
        var mixed = Path.Combine(dir, "track_mix.wav");
        TrackMixer.Mix([trackA, trackB], mixed);
        var mixedInfo = WavReader.ReadInfo(mixed);
        Check("音轨合并：时长取最长音轨", Math.Abs(mixedInfo.DurationSeconds - 0.4) < 0.01,
            mixedInfo.DurationSeconds.ToString("F3"));
        Check("音轨合并：输出为立体声", mixedInfo.Channels == 2);
        Check("音轨合并：振幅按帧相加", Math.Abs(WavReader.ReadPeaks(mixed, 256).PeakAmplitude - 0.7) < 0.02,
            WavReader.ReadPeaks(mixed, 256).PeakAmplitude.ToString("F3"));
    }

    private static int ReadBitDepth(string path) => BitConverter.ToInt16(File.ReadAllBytes(path), 34);

    /// <summary>Mean absolute sample value per channel, used to compare the stereo image.</summary>
    private static (double Left, double Right) ReadChannelLevels(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var channels = BitConverter.ToInt16(bytes, 22);
        var bytesPerSample = BitConverter.ToInt16(bytes, 34) / 8;
        var frames = (bytes.Length - 44) / (channels * bytesPerSample);
        double left = 0;
        double right = 0;
        for (var i = 0; i < frames; i++)
        {
            var offset = 44 + i * channels * bytesPerSample;
            left += Math.Abs(ReadSample(bytes, offset, bytesPerSample));
            right += Math.Abs(ReadSample(bytes, offset + bytesPerSample, bytesPerSample));
        }

        return (left / Math.Max(1, frames), right / Math.Max(1, frames));
    }

    private static double ReadSample(byte[] bytes, int offset, int bytesPerSample)
    {
        if (bytesPerSample == 3)
        {
            var value = BitConverter.ToUInt16(bytes, offset) | ((sbyte)bytes[offset + 2] << 16);
            return value / 8388608.0;
        }

        return BitConverter.ToInt16(bytes, offset) / 32768.0;
    }

    private static void WriteSineWav(string path, int sampleRate, double seconds, double frequency, double amplitude)
    {
        var frames = (int)(sampleRate * seconds);
        const short channels = 2;
        const short bits = 16;
        var dataBytes = frames * channels * bits / 8;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write("data"u8);
        writer.Write(dataBytes);

        for (var i = 0; i < frames; i++)
        {
            var v = (short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude * short.MaxValue);
            writer.Write(v);
            writer.Write(v);
        }
    }

    private static void WriteMonoSineWav(string path, int sampleRate, double seconds, double frequency, double amplitude)
    {
        var frames = (int)(sampleRate * seconds);
        const short channels = 1;
        const short bits = 16;
        var dataBytes = frames * channels * bits / 8;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write("data"u8);
        writer.Write(dataBytes);

        for (var i = 0; i < frames; i++)
        {
            var v = (short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude * short.MaxValue);
            writer.Write(v);
        }
    }

    // ------------------------------------------------------------------
    // 5. Segment timeline rules: overlaps, transition points, and right-side pushing
    // ------------------------------------------------------------------
    private static void TestSegmentLayout()
    {
        var first = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "G4", BeatStart = 1, BeatEnd = 2.5 };
        var second = new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 2, BeatEnd = 4 };
        var third = new VoiceSegment { Audio = "c.wav", SrcPitch = "D4", DstPitch = "C4", BeatStart = 4, BeatEnd = 5 };

        var track = new LyricDocument
        {
            Segments = [first, second, third],
            PitchLine =
            [
                new PitchPoint { SegmentId = first.Id, Beat = 1, Pitch = "G4" },
                new PitchPoint { SegmentId = first.Id, Beat = 2.2, Pitch = "G4" },
                new PitchPoint { SegmentId = second.Id, Beat = 3, Pitch = "E4" },
                new PitchPoint { SegmentId = third.Id, Beat = 4.5, Pitch = "C4" },
            ],
        };

        var overlaps = SegmentLayout.Overlaps(track);
        Check("布局：识别一处相邻重叠",
            overlaps.Count == 1 && Math.Abs(overlaps[0].Start - 2) < 1e-9 && Math.Abs(overlaps[0].End - 2.5) < 1e-9,
            string.Join("; ", overlaps.Select(o => $"{o.Start:0.##}-{o.End:0.##}")));
        Check("布局：重叠区内部判定", SegmentLayout.IsInOverlap(track, 2.2) && !SegmentLayout.IsInOverlap(track, 2));
        Check("布局：无重叠时不相交",
            SegmentLayout.Overlaps([first, third]).Count == 0);

        SegmentLayout.SyncTransitionPoints(track);
        var transition = track.PitchLine.FirstOrDefault(p => p.IsTransition);
        Check("布局：重叠区生成中心渐变节点",
            transition is not null && transition.SegmentId == second.Id && Math.Abs(transition.Beat - 2.25) < 1e-9,
            transition is null ? "（无）" : $"拍 {transition.Beat:0.###}");
        var clamped = track.PitchLine.Last(p => p.SegmentId == first.Id && !p.IsTransition);
        Check("布局：普通控制点被挤出重叠区", Math.Abs(clamped.Beat - 2) < 1e-9,
            clamped.Beat.ToString("0.###"));

        SegmentLayout.PushAfter(track, first, 2.5);
        Check("布局：向右推挤保持原间隔",
            Math.Abs(second.BeatStart - 2.5) < 1e-9 && Math.Abs(second.BeatEnd - 4.5) < 1e-9
            && Math.Abs(third.BeatStart - 4.5) < 1e-9 && Math.Abs(third.BeatEnd - 5.5) < 1e-9,
            $"{second.BeatStart:0.##}-{second.BeatEnd:0.##} / {third.BeatStart:0.##}-{third.BeatEnd:0.##}");
        Check("布局：被推挤音块的节点同步后移",
            Math.Abs(track.PitchLine.First(p => p.SegmentId == second.Id && !p.IsTransition).Beat - 3.5) < 1e-9);

        SegmentLayout.SyncTransitionPoints(track);
        Check("布局：重叠消失后渐变节点被清理", !track.PitchLine.Any(p => p.IsTransition));
        Check("布局：克隆保留渐变标记",
            new LyricDocument { PitchLine = [new PitchPoint { Beat = 1, Pitch = "G4", IsTransition = true }] }
                .Clone().PitchLine[0].IsTransition);

        var a = new VoiceSegment { Audio = "a.wav", SrcPitch = "D4", DstPitch = "G4", BeatStart = 1, BeatEnd = 4 };
        var b = new VoiceSegment { Audio = "b.wav", SrcPitch = "D4", DstPitch = "E4", BeatStart = 2, BeatEnd = 3.5 };
        var c = new VoiceSegment { Audio = "c.wav", SrcPitch = "D4", DstPitch = "C4", BeatStart = 3, BeatEnd = 5 };
        var stacked = new LyricDocument
        {
            Segments = [a, b, c],
            PitchLine =
            [
                new PitchPoint { SegmentId = b.Id, Beat = 2.5, Pitch = "E4" },
                new PitchPoint { SegmentId = c.Id, Beat = 4, Pitch = "C4" },
            ],
        };
        Check("布局：强制消除重叠", SegmentLayout.RemoveOverlaps(stacked)
            && SegmentLayout.Overlaps(stacked).Count == 0
            && Math.Abs(b.BeatStart - 4) < 1e-9 && Math.Abs(c.BeatStart - 5.5) < 1e-9
            && Math.Abs(c.BeatEnd - 7.5) < 1e-9,
            $"{a.BeatStart:0.##}-{a.BeatEnd:0.##} / {b.BeatStart:0.##}-{b.BeatEnd:0.##} / {c.BeatStart:0.##}-{c.BeatEnd:0.##}");
        Check("布局：被消除重叠的节点同步平移",
            Math.Abs(stacked.PitchLine.First(p => p.SegmentId == b.Id).Beat - 4.5) < 1e-9);

        var roomy = new LyricDocument
        {
            Segments =
            [
                new VoiceSegment { Audio = "a.wav", BeatStart = 1, BeatEnd = 3 },
                new VoiceSegment { Audio = "b.wav", BeatStart = 4, BeatEnd = 6 },
            ],
        };
        Check("布局：新音符插入空档保持原位", Math.Abs(SegmentLayout.FindFreeStart(roomy, 3, 0.5) - 3) < 1e-9);
        Check("布局：新音符压住旧音符时后移",
            Math.Abs(SegmentLayout.FindFreeStart(roomy, 2.5, 1) - 3) < 1e-9
            && Math.Abs(SegmentLayout.FindFreeStart(roomy, 3, 2) - 6) < 1e-9);
    }

    // ------------------------------------------------------------------
    // 6. Engine handshake
    // ------------------------------------------------------------------
    private static EngineOptions LoadOptions()
    {
        var discovered = EngineOptions.Discover();
        var settings = Path.Combine(discovered.RepositoryRoot, "ui", "engine.settings.json");
        return File.Exists(settings) ? EngineOptions.Load(settings) : discovered;
    }

    private static async Task TestEngineHandshakeAsync(bool verbose)
    {
        var options = LoadOptions();
        Console.WriteLine($"  仓库根目录: {options.RepositoryRoot}");
        Console.WriteLine($"  Python    : {options.PythonPath}");

        if (!File.Exists(options.BridgeScriptPath))
        {
            Check("桥接脚本存在", false, options.BridgeScriptPath);
            return;
        }

        await using var engine = new PythonEngineClient(options);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.StartupTimeoutSeconds));
        try
        {
            await engine.InitializeAsync(timeout.Token);
            Check("引擎握手成功", engine.IsReady, $"Python {engine.PythonVersion}");
            if (verbose)
                Console.WriteLine($"  Python 版本: {engine.PythonVersion}");
        }
        catch (Exception ex)
        {
            Check("引擎握手成功", false, ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // 5. End-to-end render (optional)
    // ------------------------------------------------------------------
    private static async Task TestRenderAsync(bool enabled)
    {
        if (!enabled)
        {
            Console.WriteLine("  （跳端到端渲染，加 -- --render 开启）");
            return;
        }

        var options = LoadOptions();
        var library = options.LibraryRoot;
        var files = new[] { "_で.wav", "_い.wav" }
            .Select(n => Path.Combine(library, n))
            .ToArray();

        if (files.Any(f => !File.Exists(f)))
        {
            Check("端到端渲染", false, "声库示例音频不存在：" + library);
            return;
        }

        var project = new ProjectDocument { Name = "自检渲染" };
        var lyric = new LyricDocument
        {
            Name = "主旋律",
            Segments =
            [
                // No manual formants: the opt-in render exercises the in-app decomposition end to end.
                new VoiceSegment { Audio = files[0], SrcPitch = "D4", DstPitch = "G4", BeatStart = 1, BeatEnd = 2, KeepUnvoicedHead = true, Vowel = "e" },
                new VoiceSegment { Audio = files[1], SrcPitch = "D4", DstPitch = "G4", BeatStart = 2, BeatEnd = 3, Vowel = "i" },
            ],
            PitchLine =
            [
                new PitchPoint { Beat = 1, Pitch = "G4" },
                new PitchPoint { Beat = 3, Pitch = "G4" },
            ],
        };
        lyric.Phrase = LyricPhrase.FromSegments(lyric.Segments);
        var parameters = new ParameterSet { Name = "主旋律参数" };
        parameters.Base.AddBreath = true;
        parameters.Base.BitDepth = 24;
        var singer = new SingerDocument
        {
            Name = "主旋律",
            LibraryRoot = library,
            LyricId = lyric.Id,
            ParameterSetId = parameters.Id,
        };
        project.Lyrics.Add(lyric);
        project.ParameterSets.Add(parameters);
        project.Singers.Add(singer);

        var output = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "render.wav");
        if (File.Exists(output))
            File.Delete(output);

        await using var engine = new PythonEngineClient(options);
        try
        {
            var progress = new Progress<EngineEvent>(e =>
            {
                if (e.Kind == EngineEventKind.Log && e.Message.Length > 0)
                    Console.WriteLine("    [engine] " + e.Message);
            });

            await engine.InitializeAsync();

            var analysis = await engine.AnalyzeVoicebankAsync(library, progress);
            VoicebankAnalysisCache.Set(library, analysis);
            Check("端到端：声库分解得到音节", analysis.Phonemes.Count > 0, $"{analysis.Phonemes.Count} 个音节");
            Check("端到端：分解覆盖歌词音节",
                analysis.TryGetMeasurement("_で", out _) && analysis.TryGetMeasurement("_い", out _));

            var plan = SingerRenderPlan.Build(project, singer, 0, 1);
            Check("端到端：源音高由实测基频校准",
                analysis.TryGetMeasurement("_で", out var measured)
                && plan.Segments[0].SrcPitch == PitchMath.ToPitchName(PitchMath.HzToSemitones(measured.F0Hz)),
                plan.Segments[0].SrcPitch);

            var result = await engine.RenderAsync(
                new RenderRequest(project, plan, output), progress);
            Check("端到端渲染产出文件", File.Exists(result.OutputPath) && new FileInfo(result.OutputPath).Length > 44);
            Check("端到端渲染时长 > 0", result.DurationSeconds > 0.05, result.DurationSeconds.ToString("F2"));
        }
        catch (Exception ex)
        {
            Check("端到端渲染", false, ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // ------------------------------------------------------------------
    // 12. Timbre profile (*.vbtimbre.json), project factory, sample resolver, i18n
    // ------------------------------------------------------------------
    private static void TestTimbreProfile()
    {
        var source = new SynthesisSettings
        {
            FollowRatio = [0.9, 0.1, 0.2, 0.3, 0.4, 0.05, 0.0],
            BandRatios = [1.2, 0.8, 1.0, 1.0, 0.7, 1.1, 0.9, 1.0],
            BandWidthHz = 400,
            BreathyThr = 0.42,
            ApScale = 0.31,
            ApMax = 0.11,
            AddBreath = false,
            BreathGain = 2.5,
            BreathFollowPitch = false,
            BreathShapeToMain = false,
            Jitter = 7.5,
            Shimmer = 3.5,
        };

        var path = Path.Combine(Path.GetTempPath(), "vocalb1-selftest-timbre.vbtimbre.json");
        TimbreProfile.From(source).Save(path);
        var loaded = TimbreProfile.Load(path);

        var target = new SynthesisSettings();
        var skipped = loaded.ApplyTo(target);
        Check("音色：往返保留七段跟随比",
            skipped.Count == 0 && target.FollowRatio.SequenceEqual(source.FollowRatio),
            string.Join(";", skipped));
        Check("音色：往返保留八段能量比", target.BandRatios.SequenceEqual(source.BandRatios));
        Check("音色：标量参数往返一致",
            Math.Abs(target.BandWidthHz - 400) < 1e-9 && Math.Abs(target.BreathyThr - 0.42) < 1e-9
            && Math.Abs(target.ApScale - 0.31) < 1e-9 && Math.Abs(target.ApMax - 0.11) < 1e-9
            && Math.Abs(target.BreathGain - 2.5) < 1e-9 && Math.Abs(target.Jitter - 7.5) < 1e-9
            && Math.Abs(target.Shimmer - 3.5) < 1e-9);
        Check("音色：开关参数往返一致",
            !target.AddBreath && !target.BreathFollowPitch && !target.BreathShapeToMain);

        var outOfRange = TimbreProfile.From(source);
        outOfRange.BandWidthHz = 99999;
        outOfRange.BreathyThr = -5;
        outOfRange.Jitter = 1e9;
        var clamped = new SynthesisSettings();
        var clampSkipped = outOfRange.ApplyTo(clamped);
        Check("音色：越界值按滑块范围钳制",
            clampSkipped.Count == 0 && Math.Abs(clamped.BandWidthHz - 5000) < 1e-9
            && Math.Abs(clamped.BreathyThr) < 1e-9 && Math.Abs(clamped.Jitter - 100) < 1e-9,
            $"{clamped.BandWidthHz}/{clamped.BreathyThr}/{clamped.Jitter}");

        var shortBands = TimbreProfile.From(source);
        shortBands.FollowRatio = [0.1, 0.2, 0.3];
        var guarded = new SynthesisSettings();
        var guardSkipped = shortBands.ApplyTo(guarded);
        Check("音色：段数不符的数组被跳过且不改原值",
            guardSkipped.Any(x => x.Contains("followRatio"))
            && guarded.FollowRatio.SequenceEqual(new SynthesisSettings().FollowRatio),
            string.Join(";", guardSkipped));

        var nan = TimbreProfile.From(source);
        nan.BandRatios[0] = double.NaN;
        var nanTarget = new SynthesisSettings();
        var nanSkipped = nan.ApplyTo(nanTarget);
        Check("音色：NaN 被跳过且不改原值",
            nanSkipped.Any(x => x.Contains("bandRatios"))
            && nanTarget.BandRatios.SequenceEqual(new SynthesisSettings().BandRatios),
            string.Join(";", nanSkipped));

        // Version 2 packages carry the node graph, so the parameter routing travels with the timbre.
        var graph = new ParameterNodeGraph();
        var number = graph.Add(NodeKind.Number, 0, 0);
        number.Value = 0.75;
        var graphBreath = graph.Add(NodeKind.BreathParameters, 200, 0);
        var graphOutput = graph.Add(NodeKind.ParameterOutput, 400, 0);
        graph.Connect(number.Id, 0, graphBreath.Id, 3);
        graph.Connect(graphBreath.Id, 0, graphOutput.Id, ParameterNodeGraph.BreathSocket);

        var graphPath = Path.Combine(Path.GetTempPath(), "vocalb1-selftest-timbre-graph.vbtimbre.json");
        TimbreProfile.From(source, graph).Save(graphPath);
        var graphLoaded = TimbreProfile.Load(graphPath);
        Check("音色：往返保留节点图",
            graphLoaded.Graph is { } restored
            && restored.Nodes.Count == graph.Nodes.Count
            && restored.Links.Count == graph.Links.Count);
        Check("音色：含节点图的包版本为 2", graphLoaded.Version == 2);

        var graphValues = new NodeGraphEvaluator(
            graphLoaded.Graph!, Globals(), VoicebankFormantProfile.Load(null), key => 0).EvaluateOutputs();
        Check("音色：导入的节点图求值一致",
            graphValues.TryGetValue("breathGain", out var graphBreathValue)
            && Math.Abs(graphBreathValue - 0.75) < 1e-9);
        File.Delete(graphPath);

        var legacy = TimbreProfile.From(source);
        legacy.Graph = null;
        legacy.Version = 1;
        var legacyPath = Path.Combine(Path.GetTempPath(), "vocalb1-selftest-timbre-v1.vbtimbre.json");
        legacy.Save(legacyPath);
        var legacyLoaded = TimbreProfile.Load(legacyPath);
        Check("音色：旧版无节点图的包仍可导入",
            legacyLoaded.Graph is null
            && legacyLoaded.ApplyTo(new SynthesisSettings()).Count == 0);
        File.Delete(legacyPath);

        File.Delete(path);
    }

    private static void TestProjectFactory()
    {
        var project = ProjectFactory.CreateEmpty();
        Check("工厂：空工程各有一个歌手/歌词/参数组",
            project.Singers.Count == 1 && project.Lyrics.Count == 1 && project.ParameterSets.Count == 1);
        Check("工厂：新工程格式版本为 4.0",
            project.Format == ProjectDocument.FormatName && project.FormatVersion == "4.0");

        var singer = project.Singers[0];
        var lyric = project.FindLyric(singer.LyricId);
        var parameters = project.FindParameterSet(singer.ParameterSetId);
        Check("工厂：歌手引用的歌词与参数组都能解析", lyric is not null && parameters is not null);
        Check("工厂：参数组自带共振峰节点图", parameters is not null && parameters.Graph.Nodes.Count > 0);

        var before = project.ParameterSets.Count;
        var second = ProjectFactory.AddSingerBundle(project, "歌手 1", null, parameters);
        Check("工厂：共享参数组时不新增参数块",
            project.ParameterSets.Count == before && second.ParameterSetId == parameters!.Id);
        Check("工厂：同名歌手自动加序号", second.Name == "歌手 1 (2)", second.Name);

        var demo = ProjectFactory.CreateDemo(@"Z:\vocalb1-no-such-bank");
        var demoLyric = demo.FindLyric(demo.Singers[0].LyricId);
        Check("工厂：声库缺失时不生成演示音块也不抛错",
            demo.Singers.Count == 1 && demoLyric is not null && demoLyric.Segments.Count == 0);
    }

    private static void TestVoicebankResolver()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), "vocalb1-no-such-bank");
        var resolver = new VoicebankSampleResolver(missingRoot);

        StageException? error = null;
        try
        {
            resolver.Resolve(new VoiceSegment { Phoneme = "_あ" }, "测试歌手", resolveFromVoicebank: true);
        }
        catch (StageException ex)
        {
            error = ex;
        }

        Check("声库：找不到样本抛 StageException", error is not null);
        Check("声库：错误带类名与阶段",
            error is not null && error.ClassName == nameof(VoicebankSampleResolver) && error.Stage == "resolve",
            error?.Message);
        Check("声库：错误信息含歌手名与声库路径",
            error is not null && error.Message.Contains("测试歌手") && error.Message.Contains("vocalb1-no-such-bank"));

        var wav = Path.Combine(Path.GetTempPath(), "vocalb1-selftest-sample.wav");
        File.WriteAllBytes(wav, new byte[44]);
        var absolute = new VoiceSegment { Audio = wav, PreferAbsoluteAudio = true, Phoneme = "_あ" };
        Check("声库：PreferAbsoluteAudio 时用绝对路径",
            resolver.Resolve(absolute, "测试歌手", resolveFromVoicebank: true) == wav);
        File.Delete(wav);
    }

    private static void TestVoicebankAnalysisStore()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "analysis-store");
        var bank = Path.Combine(baseDir, "bank");
        var emptyBank = Path.Combine(baseDir, "empty-bank");
        var cache = Path.Combine(bank, VoicebankAnalysisStore.FolderName);
        Directory.CreateDirectory(Path.Combine(bank, "sub"));
        Directory.CreateDirectory(emptyBank);
        File.WriteAllBytes(Path.Combine(bank, "_あ.wav"), new byte[64]);
        File.WriteAllBytes(Path.Combine(bank, "sub", "_い.wav"), new byte[32]);

        try
        {
            var analysis = new VoicebankAnalysis();
            analysis.Phonemes["_あ"] = new PhonemeMeasurement
            {
                Formants = [800, 1200, 2500, 3400, 4000, 4500, 5000],
                F0Hz = 261.63,
                Aperiodicity = 0.2,
                BreathFactor = 1.1,
            };
            analysis.Vowels["a"] = [810, 1210, 2510, 3410, 4010, 4510, 5010];
            analysis.Breath["a"] = 1.35;
            analysis.Failed.Add("_ん: 没有足够的浊音帧");

            Check("声库缓存：指纹随样本变化",
                VoicebankAnalysisStore.Fingerprint(bank).Length == 64
                && VoicebankAnalysisStore.Fingerprint(emptyBank).Length == 0);

            Check("声库缓存：写入声库目录内",
                VoicebankAnalysisStore.Save(bank, analysis)
                && VoicebankAnalysisStore.FilePathFor(bank) is { } saved
                && File.Exists(saved)
                && string.Equals(Path.GetDirectoryName(saved), cache, StringComparison.OrdinalIgnoreCase));

            Check("声库缓存：文件名与声库内容哈希绑定",
                VoicebankAnalysisStore.FilePathFor(bank) is { } current
                && Path.GetFileNameWithoutExtension(current)
                    .Equals(VoicebankAnalysisStore.Fingerprint(bank), StringComparison.OrdinalIgnoreCase));

            Check("声库缓存：可从磁盘还原",
                VoicebankAnalysisStore.TryLoad(bank, out var restored)
                && restored.Source == "cache"
                && restored.TryGetMeasurement("あ", out var restoredEntry)
                && Math.Abs(restoredEntry.Formants[0] - 800) < 1e-9
                && restored.Breath["a"] == 1.35
                && restored.Failed.Count == 1);

            VoicebankAnalysisCache.TryGet(bank, out var viaCache, out var fromDisk);
            Check("声库缓存：内存未命中时回落到磁盘",
                fromDisk && viaCache is not null && viaCache.Phonemes.ContainsKey("_あ"));

            // Changing a sample changes the fingerprint, so the old entry can never be picked up.
            File.AppendAllText(Path.Combine(bank, "_あ.wav"), "\0");
            Check("声库缓存：样本变化后缓存失效",
                !VoicebankAnalysisStore.TryLoad(bank, out _));

            VoicebankAnalysisStore.Save(bank, analysis);
            Check("声库缓存：新指纹替换旧条目",
                Directory.GetFiles(cache, "*.json").Length == 1);

            VoicebankAnalysisStore.Delete(bank);
            Check("声库缓存：删除后不再命中",
                !VoicebankAnalysisStore.TryLoad(bank, out _)
                && Directory.GetFiles(cache, "*.json").Length == 0);

            VoicebankAnalysisStore.Save(bank, analysis);
            VoicebankAnalysisCache.Clear();
            Check("声库缓存：清空后没有残留文件",
                Directory.GetFiles(cache, "*.json").Length == 0);

            // Malformed cache files must never break a lookup.
            var path = VoicebankAnalysisStore.FilePathFor(bank);
            File.WriteAllText(path!, "{ not json");
            Check("声库缓存：损坏文件按未命中处理",
                !VoicebankAnalysisStore.TryLoad(bank, out _));
        }
        finally
        {
            VoicebankAnalysisCache.Invalidate(bank);
            try { Directory.Delete(baseDir, true); } catch (Exception) { /* best effort */ }
        }
    }

    private static void TestMeasuredFormants()
    {
        var root = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "measured");
        Directory.CreateDirectory(root);

        var analysis = new VoicebankAnalysis();
        analysis.Phonemes["_あ"] = new PhonemeMeasurement
        {
            Formants = [800, 1200, 2500, 3400, 4000, 4500, 5000],
            F0Hz = 261.63,
            Aperiodicity = 0.2,
            BreathFactor = 1.1,
        };
        analysis.Vowels["a"] = [810, 1210, 2510, 3410, 4010, 4510, 5010];
        analysis.Breath["a"] = 1.35;
        analysis.Failed.Add("_ん: ValueError: 没有足够的浊音帧");
        VoicebankAnalysisCache.Set(root, analysis);

        var measured = VoicebankFormantProfile.Load(root);
        Check("实测共振峰：内存分解结果被识别", measured.IsMeasured);
        Check("实测共振峰：音素查找兼容有无下划线",
            measured.Resolve(string.Empty, "あ")[0] == 800
            && measured.Resolve(string.Empty, "_あ")[0] == 800);
        Check("实测共振峰：实测基频换算为源音高",
            measured.TryGetSampleMeasurement("あ", out var measurement)
            && PitchMath.ToPitchName(PitchMath.HzToSemitones(measurement.F0Hz)) == "C4");
        Check("实测共振峰：音素级气声优先于元音行",
            Math.Abs(measured.BreathFactor(string.Empty, "あ") - 1.1) < 1e-9
            && Math.Abs(measured.BreathFactor("a") - 1.35) < 1e-9);
        Check("实测共振峰：失败样本被记录", measured.FailedSamples.Count == 1);

        var missing = false;
        try
        {
            measured.Resolve(string.Empty, "か");
        }
        catch (StageException)
        {
            missing = true;
        }
        Check("实测共振峰：缺音节直接报错", missing);

        var emptyRoot = Path.Combine(Path.GetTempPath(), "VocalB1SelfTest", "no-analysis");
        Directory.CreateDirectory(emptyRoot);
        var unmeasured = VoicebankFormantProfile.Load(emptyRoot);
        var unmeasuredError = false;
        try
        {
            unmeasured.Resolve(string.Empty, "あ");
        }
        catch (StageException)
        {
            unmeasuredError = true;
        }
        Check("实测共振峰：没有分解结果报错", unmeasuredError);

        var lyric = new LyricDocument
        {
            Segments =
            [
                new VoiceSegment { Phoneme = "あ", BeatStart = 1, BeatEnd = 2 },
                new VoiceSegment { Phoneme = "か", BeatStart = 2, BeatEnd = 3 },
            ],
        };
        var singer = new SingerDocument { Name = "实测歌手", LibraryRoot = root };
        var issues = ProjectValidator.ValidateVoicebank(lyric, singer);
        Check("实测共振峰：校验只报告缺失音节",
            issues.Count(i => i.Severity == ProjectIssueSeverity.Error) == 1
            && issues.Where(i => i.Severity == ProjectIssueSeverity.Error)
                .All(i => i.Message.Contains("か") && !i.Message.Contains("あ")),
            string.Join(";", issues.Select(i => i.Message)));

        VoicebankAnalysisCache.Invalidate(root);
        Check("实测共振峰：缓存可失效", !VoicebankFormantProfile.Load(root).IsMeasured);

        var wire = JsonSerializer.Deserialize<VoicebankAnalysis>("""
            {
              "phonemes": { "_あ": { "formants": [800, 1200, 2500, 3400, 4000, 4500, 5000],
                                       "f0Hz": 261.6, "aperiodicity": 0.2, "breathFactor": 1.1 } },
              "vowels": { "a": [810, 1210, 2510, 3410, 4010, 4510, 5010] },
              "breath": { "a": 1.1 },
              "failed": ["_ん: ValueError: 没有足够的浊音帧"],
              "source": "python-bridge",
              "generatedAt": "2026-11-15T12:00:00"
            }
            """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Check("实测共振峰：引擎返回的 JSON 可反序列化",
            wire is not null
            && wire.TryGetMeasurement("あ", out var typed)
            && typed.Formants.Length == 7
            && Math.Abs(typed.F0Hz - 261.6) < 1e-6
            && wire.Failed.Count == 1);

        Directory.Delete(root, true);
        Directory.Delete(emptyRoot, true);
    }

    private static void TestLocalization()
    {
        var dir = Path.Combine(EngineOptions.Discover().RepositoryRoot, "languages");
        var langs = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var code in new[] { "zh", "en", "ja" })
        {
            var path = Path.Combine(dir, code + ".json");
            if (!File.Exists(path))
            {
                Check($"三语：{code}.json 存在", false, path);
                continue;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.GetProperty("entries").EnumerateObject())
                map[prop.Name] = prop.Value.GetString() ?? string.Empty;
            langs[code] = map;
        }

        // 中文是源语言：键本身就是中文原文，所以 zh.json 的 entries 允许为空；
        // en/ja 才是译文表，两者的键集合必须与中文键完全一致。
        Check("三语：字典文件都能解析", langs.Count == 3,
            string.Join("/", langs.Select(kv => $"{kv.Key}={kv.Value.Count}")));

        if (langs.Count != 3)
            return;

        var zh = langs["zh"];
        var en = langs["en"];
        var ja = langs["ja"];

        Check("三语：英日译文条目数一致且完整",
            en.Count > 400 && ja.Count == en.Count,
            $"zh={zh.Count}/en={en.Count}/ja={ja.Count}");

        Check("三语：英文与日文键集合完全一致",
            en.Keys.ToHashSet().SetEquals(ja.Keys),
            $"en={en.Count}/ja={ja.Count}");

        Check("三语：中文词条为空或与译文键集合一致",
            zh.Count == 0 || zh.Keys.ToHashSet().SetEquals(en.Keys),
            $"zh={zh.Count}");

        var empty = langs
            .Where(kv => kv.Key != "zh")
            .SelectMany(kv => kv.Value
                .Where(p => string.IsNullOrWhiteSpace(p.Value))
                .Select(p => $"{kv.Key}:{p.Key}"))
            .ToList();
        Check("三语：译文没有空词条", empty.Count == 0, string.Join(",", empty.Take(5)));

        // 只查汉字：英文条目里出现「例如：こんにちは」这种假名示例是正常的
        var han = new System.Text.RegularExpressions.Regex(@"[\u4e00-\u9fff]");
        var leaked = en.Where(p => han.IsMatch(p.Value)).Select(p => p.Key).ToList();
        Check("三语：英文译文里没有汉字", leaked.Count == 0, string.Join(",", leaked.Take(5)));
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        _total++;
        if (ok)
        {
            Console.WriteLine($"  [PASS] {name}");
            return;
        }

        _failures++;
        Console.WriteLine($"  [FAIL] {name}" + (detail is null ? "" : $" — {detail}"));
    }
}
