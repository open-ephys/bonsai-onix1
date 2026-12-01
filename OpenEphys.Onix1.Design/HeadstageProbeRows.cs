using System;
using Hexa.NET.ImGui;
using OpenEphys.EphysVisualization.Design;

namespace OpenEphys.Onix1.Design
{
    /// <summary>
    /// Draws the per-probe rows shared by the Neuropixels headstage panels.
    /// </summary>
    static class HeadstageProbeRows
    {
        /// <summary>
        /// Draws a probe's scan result under a heading with the probe's name and scanned model, in the scan result's
        /// color.
        /// </summary>
        /// <param name="label">The probe's name.</param>
        /// <param name="scan">The probe's scan result.</param>
        /// <param name="enabled">Whether the probe is enabled, which the button that loads the scanned model needs.</param>
        /// <param name="busy">Whether a scan or survey is running, which disables the button that loads the scanned
        /// model.</param>
        /// <param name="scannedModel">The model New offers a layout for that matches the scanned probe, or
        /// <c>null</c> for none, which hides the button that loads it.</param>
        /// <param name="loadScannedModel">Loads the layout for <paramref name="scannedModel"/>.</param>
        /// <param name="mismatchedModel">The model of the loaded channel configuration when it does not match the
        /// scanned probe, or <c>null</c>.</param>
        internal static void DrawScanResult(string label, NeuropixelsV1ScanState scan, bool enabled, bool busy,
            string scannedModel, Action loadScannedModel, string mismatchedModel)
        {
            var status = scan.Status;
            bool detected = status == NeuropixelsV1ScanStatus.Detected;
            var result = status switch
            {
                NeuropixelsV1ScanStatus.Running => "scanning...",
                NeuropixelsV1ScanStatus.Detected => scan.PartNumber,
                NeuropixelsV1ScanStatus.NotDetected => "not detected",
                _ => "not scanned",
            };
            ImGui.PushStyleColor(ImGuiCol.Text, detected ? ImGuiPalette.BrightFern
                : status == NeuropixelsV1ScanStatus.Running ? ImGui.GetColorU32(ImGuiCol.Text)
                : ImGui.GetColorU32(ImGuiCol.TextDisabled));
            ImGui.TextUnformatted($"{label}: {result}");
            ImGui.PopStyleColor();

            if (detected)
            {
                ImGuiWidgets.InfoRow("Part No.", scan.PartNumber);
                ImGuiWidgets.InfoRow("SN", scan.SerialNumber.ToString());

                if (scannedModel != null)
                {
                    ImGui.BeginDisabled(busy || !enabled);
                    if (ImGui.Button($"Create new config. ->##{label}"))
                        loadScannedModel();
                    ImGui.EndDisabled();
                    ImGuiWidgets.Tooltip($"Load the {scannedModel} layout into {label}, as choosing it from New " +
                        $"does, and show {label}'s tab. Asks first if there are unsaved changes, and leaves the " +
                        "current file untouched.",
                        busy ? "Not while a scan or survey is running." : $"{label} is disabled.");
                }

                // NB: next to the button that fixes it.
                if (mismatchedModel != null)
                {
                    if (scannedModel != null) ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, ImGuiPalette.AmberGold);
                    ImGui.TextUnformatted($"layout is {mismatchedModel}");
                    ImGui.PopStyleColor();
                    ImGuiWidgets.Tooltip($"The scan found a {scan.PartNumber}, but {label}'s channel configuration " +
                        $"is for a {mismatchedModel}, so the workflow will not run." +
                        (scannedModel != null ? $" Use New config. to load the {scannedModel} layout." : ""));
                }
            }

            ImGui.Spacing();
        }

        /// <summary>
        /// Draws a probe's enable checkbox, labeled with the probe's name. Returns whether the user changed
        /// <paramref name="enabled"/>.
        /// </summary>
        /// <param name="label">The probe's name.</param>
        /// <param name="enabled">Whether the probe is enabled.</param>
        /// <param name="busy">Whether a scan or survey is running, which disables the checkbox.</param>
        internal static bool DrawEnableCheckbox(string label, ref bool enabled, bool busy)
        {
            ImGui.BeginDisabled(busy);
            bool changed = ImGui.Checkbox($"{label}##enable", ref enabled);
            ImGui.EndDisabled();
            ImGuiWidgets.Tooltip($"Enable {label}. A disabled probe is not configured or recorded by the workflow, " +
                "is left out of the survey, and its tab is greyed out. The scan reads every probe, enabled or not. " +
                "This sets the probe's Enable property.",
                "Not while a scan or survey is running.");
            return changed;
        }

        /// <summary>
        /// Says that the probe <paramref name="label"/> needs a channel configuration, and how to choose one.
        /// </summary>
        internal static string NoChannelConfiguration(string label) =>
            $"{label} needs a channel configuration. In its tab, choose a probe model from New, or open a " +
            "ProbeInterface file.";
    }
}
