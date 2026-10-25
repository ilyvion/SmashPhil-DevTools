using HarmonyLib;
using UnityEngine;
using Verse;

namespace DevTools;

internal static class MuteAudio
{
  // Mutes the listener rather than changing the volume preferences, so the muted volume is never saved to disk.
  public static void Enable()
  {
    AudioListener.volume = 0f;
    DevHarmony.Harmony.Patch(
      original: AccessTools.Method(typeof(PrefsData), nameof(PrefsData.Apply)),
      postfix: new HarmonyMethod(typeof(MuteAudio), nameof(KeepMuted)));
  }

  private static void KeepMuted()
  {
    AudioListener.volume = 0f;
  }
}
