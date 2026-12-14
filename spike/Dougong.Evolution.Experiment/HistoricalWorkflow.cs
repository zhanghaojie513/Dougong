using System.Globalization;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string WorkflowVersion = "budget-reminder.v1";
    private const string WorkflowPolicy = """
        Host workflow reminder (progress only; no extra task evidence):
        Request {0}/12, including this request; {1} further requests remain.
        Current source edited from starting version: {2}. Current source has passed public verification: {3}. Public verification calls used: {4}/2.
        Load the applicable skill once. Batch independent searches/reads; avoid rereading overlapping ranges or guessing new symbol names after locating the affected path. Aim to edit by request 5 and verify by request 8, leaving room to fix diagnostics and give a final response.
        The host already established the original source fails. Do not spend build or verification calls on unchanged source. After a complete edit, prefer verify_examples: it already builds, so a separate build repeats work. Use actual diagnostics if it fails. Never treat a build as behavioral success.
        If current source has passed public verification, finish with a concise summary now; further builds or rereads are unnecessary. An edit invalidates the old pass. With one or zero further requests, avoid starting a new exploration cycle; prioritize verifying the current repair and then ending the turn. If verification has not passed, say so honestly. Preserve the original task contract and public APIs.
        """;

    private static string WorkflowHint(int call, bool edited, bool publicPass, int verifications) =>
        string.Format(CultureInfo.InvariantCulture, WorkflowPolicy, call, Math.Max(0, 12 - call), edited, publicPass, verifications);
}
