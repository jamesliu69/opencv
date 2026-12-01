using VisionPro.Security;

namespace VisionPro
{
    internal static class MultiCameraGroupVerification
    {
        internal static void Run(string root)
        {
            string fixture = Path.Combine(root, "multi-camera-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixture);
            Task.Run(() => RunAsync(Path.Combine(fixture, "Data"))).GetAwaiter().GetResult();
        }

        private static async Task RunAsync(string root)
        {
            string files = Path.Combine(Path.GetDirectoryName(root)!, "fixtures");
            Directory.CreateDirectory(files);
            Directory.CreateDirectory(root);
            var security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            security.CreateFirstAdministrator("fixture-admin", "Fixture-Only-Password-123");
            string top          = Path.Combine(files, "top.pgm"), bottom = Path.Combine(files, "bottom.pgm"), defect = Path.Combine(files, "bottom-ng.pgm"), corrupt = Path.Combine(files, "bad.png");
            byte[] topBytes     = [.. "P5\n64 48\n255\n"u8, .. new byte[64 * 48]];
            byte[] bottomBytes  = [.. "P5\n2 2\n65535\n"u8, 0x04, 0, 0x04, 0, 0x04, 0, 0x04, 0];
            byte[] defectBytes  = [.. "P5\n2 2\n65535\n"u8, 0x04, 0, 0x04, 0, 0x09, 0, 0x09, 0];
            byte[] corruptBytes = [0x41, 0x42, 0x43];
            File.WriteAllBytes(top,     topBytes);
            File.WriteAllBytes(bottom,  bottomBytes);
            File.WriteAllBytes(defect,  defectBytes);
            File.WriteAllBytes(corrupt, corruptBytes);
            var                     calibrations = new CalibrationRepository(Path.Combine(root, "Calibration"));
            var                     now          = DateTimeOffset.UtcNow;
            var                     calibration  = calibrations.Publish(Guid.NewGuid(), "top fixture", "fixture", now.AddMinutes(-1), now.AddDays(1), new CalibrationModel(64, 48, 9, 6, 1, [100, 0, 32, 0, 100, 24, 0, 0, 1], new double[5], 0, new double[5]), Enumerable.Range(0, 5).Select(i => new CalibrationSample($"board{i}.png", ResultFileCodec.Hash([(byte)i]), 0)).ToArray());
            var                     recipes      = new RecipeRepository(Path.Combine(root, "Recipes"), calibrations: calibrations);
            var                     tool         = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 128, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var                     first        = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "上相機", "P", [tool]) { Acquisition                                                = new AcquisitionRequirement("top",    64, 48, FramePixelFormat.Mono8), CalibrationReference = new CalibrationReference(calibration.Id, calibration.Version) }, null, "fixture");
            PublishedRecipe         second       = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "下相機", "P", [tool with { Id = Guid.NewGuid(), Threshold = 1500 }]) { Acquisition = new AcquisitionRequirement("bottom", 2,  2,  FramePixelFormat.Mono16) },                                                                                      null, "fixture");
            ResultRepository        production   = new(Path.Combine(root, "Results"));
            MultiCameraGroupService service      = new(root);
            string                  groups       = Path.Combine(root, "MultiCameraGroups");
            GroupCameraInput[] Cameras(string path) => [new("top", first, top), new("bottom", second, path)];
            TimeSpan normal = TimeSpan.FromSeconds(30);
            Task<CameraGroupResult> Inspect(Guid id, string path, TimeSpan? timeout = null, Func<bool>? auth = null) => service.InspectAsync(id, "part-001", "LOT-A", "fixture", Cameras(path), timeout ?? normal, auth ?? (() => true));
            CameraGroupResult ok = await Inspect(Guid.NewGuid(), bottom);
            Require(ok.Status == InspectionStatus.OK && ok.Cameras.Count == 2, "group OK with independent views");
            InspectionRecord a = ok.Cameras[0];
            InspectionRecord b = ok.Cameras[1];
            Require(a.RequestId != b.RequestId && a.Frame?.FrameId != b.Frame?.FrameId && a.Frame is { PixelFormat: FramePixelFormat.Mono8, Width: 64, Height: 48 } && b.Frame is { PixelFormat: FramePixelFormat.Mono16, Width: 2, Height: 2 } && a.TriggerId == ok.GroupId && b.TriggerId == ok.GroupId && a.Frame.TriggerId == ok.GroupId && b.Frame.TriggerId == ok.GroupId && a.RecipeId == first.Recipe.Id && b.RecipeId == second.Recipe.Id && a.RecipeHash == first.Hash && b.RecipeHash == second.Hash && a.SourceHash == ResultFileCodec.Hash(topBytes) && b.SourceHash == ResultFileCodec.Hash(bottomBytes), "group identity, independent format and recipe correlation");
            MultiCameraGroupService reopened  = new(root);
            CameraGroupResult       persisted = reopened.Read(ok.GroupId);
            Require(persisted.Status == InspectionStatus.OK                                     && persisted.Cameras.Select(x => x.Frame).SequenceEqual(ok.Cameras.Select(x => x.Frame)),                                                                  "group persisted frame correlation");
            Require(reopened.ReadImage(ok.GroupId, a.RequestId, false)!.SequenceEqual(topBytes) && reopened.ReadImage(ok.GroupId, b.RequestId, false)!.SequenceEqual(bottomBytes) && reopened.ReadImage(ok.GroupId, a.RequestId, true) is { Length: > 0 }, "individual raw and overlay evidence");
            Require(File.Exists(Path.Combine(groups, "Committed", ok.GroupId.ToString("N"), a.RequestId.ToString("N") + ".calibration.xml")),                                                                                                              "resolved calibration evidence archived with group");
            await Reject(() => Inspect(ok.GroupId, bottom), "repeated group id");
            CameraGroupResult ng = await Inspect(Guid.NewGuid(), defect);
            Require(ng.Status == InspectionStatus.NG && ng.Cameras[0].Status == InspectionStatus.OK && ng.Cameras[1].Status == InspectionStatus.NG, "one NG makes entire workpiece NG");
            CameraGroupResult failed = await Inspect(Guid.NewGuid(), corrupt);
            Require(failed.Status == InspectionStatus.ERROR && failed.Cameras[0].Status == InspectionStatus.OK && failed.Cameras[1].Status == InspectionStatus.ERROR && failed.Cameras[1].Frame is null && service.ReadImage(failed.GroupId, failed.Cameras[1].RequestId, false)!.SequenceEqual(corruptBytes), "decode failure cannot become OK; exact corrupt capture retained");
            CameraGroupResult missing = await Inspect(Guid.NewGuid(), Path.Combine(files, "missing.pgm"));
            Require(missing.Status == InspectionStatus.ERROR && missing.Cameras[1].Frame is null && service.ReadImage(missing.GroupId, missing.Cameras[1].RequestId, false) is null, "missing camera cannot become OK or reuse prior frame");
            CameraGroupResult expired = await Inspect(Guid.NewGuid(), bottom, TimeSpan.FromTicks(1));
            Require(expired.Status == InspectionStatus.TIMEOUT && expired.Cameras.All(x => x.Frame is null && x.Status == InspectionStatus.TIMEOUT), "group deadline prevents missing-camera OK");
            await Reject(() => service.InspectAsync(Guid.NewGuid(), "P", "", "fixture", [new GroupCameraInput("top", first, top), new GroupCameraInput("bottom", second, top)],    normal, () => true),  "same file rejected");
            await Reject(() => service.InspectAsync(Guid.NewGuid(), "P", "", "fixture", [new GroupCameraInput("top", first, top), new GroupCameraInput("top",    first,  bottom)], normal, () => true),  "duplicate camera rejected");
            await Reject(() => service.InspectAsync(Guid.NewGuid(), "P", "", "fixture", Cameras(bottom),                                                                           normal, () => false), "unauthorized group rejected");

            using(CancellationTokenSource cancel = new())
            {
                cancel.Cancel();
                await Reject(() => service.InspectAsync(Guid.NewGuid(), "P", "", "fixture", Cameras(bottom), normal, () => true, cancel.Token), "pre-admission cancellation");
            }

            // Deterministically interrupt after the first camera's committed child record.
            Guid   partialId = Guid.NewGuid();
            string partial   = Path.Combine(groups, "Pending", partialId.ToString("N"));
            bool FirstChildCommitted() => Directory.Exists(partial) && Directory.EnumerateFiles(partial, "Record.xml", SearchOption.AllDirectories).Any(p => !p.Contains(Path.DirectorySeparatorChar + "_pending" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            MultiCameraGroupService failStore = new(root, freeBytes: _ => FirstChildCommitted() ? 0L : 1024L * 1024 * 1024 * 1024);
            await Reject(() => failStore.InspectAsync(partialId, "P", "", "fixture", Cameras(bottom), normal, () => true), "storage failure after one child");
            Require(FirstChildCommitted() && service.History().Any(x => x.GroupId == partialId && x.State == GroupHistoryState.Pending) && !Directory.Exists(Path.Combine(groups, "Committed", partialId.ToString("N"))), "partial result exists only in pending");
            RejectSync(() => MultiCameraGroupService.ValidateArchive(root), "pending archive is not a complete backup");
            await Reject(() => Inspect(Guid.NewGuid(), bottom), "pending blocks admission");
            RejectSync(() => service.Read(partialId),                                     "pending has no completed verdict");
            RejectSync(() => service.Quarantine(partialId, "fixture", () => false, true), "unauthorized quarantine");
            service.Quarantine(partialId, "fixture", () => true, true);
            Require(service.History().Any(x => x.GroupId == partialId && x.State == GroupHistoryState.Aborted) && Directory.EnumerateFiles(Path.Combine(groups, "Aborted", partialId.ToString("N")), "Record.xml", SearchOption.AllDirectories).Any(), "quarantine preserves child evidence");
            await Reject(() => Inspect(partialId, bottom), "aborted group id cannot be reused");
            Require((await Inspect(Guid.NewGuid(), bottom)).Status                       == InspectionStatus.OK, "resume after quarantine");
            Require(production.Count(new ResultRepository.Filter()).Total                == 0,                   "group camera results must never enter single-camera production statistics");
            Require(service.History().Count(x => x.State == GroupHistoryState.Committed) == 6,                   "one history item per workpiece, not per camera");
            MultiCameraGroupService.ValidateArchive(root);
            string                   backup   = Path.Combine(Path.GetDirectoryName(root)!, "groups.zip");
            string                   restored = Path.Combine(Path.GetDirectoryName(root)!, "Restored");
            DataRootBackup.Inventory archived = DataRootBackup.Create(root, backup, () => true, () => true);
            Require(archived.Items.Any(x => x.Path.StartsWith("MultiCameraGroups/Committed/", StringComparison.Ordinal)) && archived.Items.Any(x => x.Path.StartsWith("MultiCameraGroups/Aborted/", StringComparison.Ordinal)), "complete backup includes committed and aborted group evidence");
            DataRootBackup.Restore(backup, restored, () => true, () => true);
            MultiCameraGroupService.ValidateArchive(restored);
            MultiCameraGroupService restoredGroups = new(restored);
            Require(restoredGroups.History().Select(x => (x.GroupId, x.State)).ToHashSet().SetEquals(service.History().Select(x => (x.GroupId, x.State))) && restoredGroups.Read(ok.GroupId).Status == InspectionStatus.OK && restoredGroups.ReadImage(ok.GroupId, b.RequestId, false)!.SequenceEqual(bottomBytes), "restored group history, state and raw evidence are identical");
            string tamperRoot = Path.Combine(groups, "Committed", ok.GroupId.ToString("N"));
            string original   = Directory.EnumerateFiles(tamperRoot, "Source.*", SearchOption.AllDirectories).First();
            File.AppendAllText(original, "tamper");
            RejectSync(() => reopened.Read(ok.GroupId),                          "tampered source rejected");
            RejectSync(() => MultiCameraGroupService.ValidateArchive(root),      "tampered committed group prevents complete backup");
            RejectSync(() => reopened.ReadImage(ok.GroupId, b.RequestId, false), "tampered sibling blocks image read");
            string another = Path.Combine(groups,   "Committed", ng.GroupId.ToString("N"));
            File.WriteAllText(Path.Combine(another, "unexpected.txt"), "extra");
            RejectSync(() => service.Read(ng.GroupId), "unlisted manifest member rejected");

            // Actual fixed Designer/resx constructor smoke, no customer data or physical acquisition.
            Exception? uiError = null;

            Thread sta = new(() =>
            {
                try
                {
                    using MultiCameraGroupDialog dialog = new(root, recipes, "fixture", () => true, () => true, () => true);
                    Require(dialog.Text.Contains("多相機", StringComparison.Ordinal) && dialog.Controls.Find("_inputGrid", true).Single() is DataGridView { Columns.Count: 3 } && dialog.Controls.Find("_cameraResults", true).Single() is DataGridView { Columns.Count: 5 } && dialog.Controls.Find("_picture", true).Single() is PictureBox && dialog.Controls.Find("_run", true).Single() is Button { Enabled: false }, "fixed designer controls and disabled incomplete admission");

                    RejectSync(() =>
                    {
                        using MultiCameraGroupDialog denied = new(root, recipes, "fixture", () => true, () => false);
                    }, "history permission enforced");
                }
                catch(Exception error)
                {
                    uiError = error;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            if(uiError is not null)
            {
                throw new InvalidOperationException("Multi-camera UI smoke failed", uiError);
            }
            Console.WriteLine("PASS multi-camera groups: real independent frames and recipes, atomic SHA, partial/error/timeout rejection, recovery, isolated history/statistics, Designer constructor");
        }

        private static async Task Reject(Func<Task<CameraGroupResult>> action, string reason)
        {
            try
            {
                _ = await action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                return;
            }
            throw new InvalidOperationException("Expected rejection: " + reason);
        }

        private static void RejectSync(Action action, string reason)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return;
            }
            throw new InvalidOperationException("Expected rejection: " + reason);
        }

        private static void Require(bool condition, string reason)
        {
            if(!condition)
            {
                throw new InvalidOperationException("Multi-camera verification: " + reason);
            }
        }
    }
}
