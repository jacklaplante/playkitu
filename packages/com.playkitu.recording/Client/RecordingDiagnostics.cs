using System;
using System.Globalization;

#nullable disable
namespace Playkitu.Client
{
    // One finite code vocabulary for proof and gameplay health; never persist arbitrary exception/response text.
    public static class RecordingDiagnostics
    {
        public const string FailureLogPrefix = "[playkitu-recording-failure-v1] ";
        public const string StartupLogPrefix = "[playkitu-recording-startup-v1] ";

        // This same finite vocabulary is linked into the owner library. A marker
        // is diagnostic evidence supplied by the client, never an access decision.
        // Unknown/credential-bearing strings must not survive either boundary.
        public static string ReadFailureLogLine(string line)
        {
            if (line == null || !line.StartsWith(FailureLogPrefix, System.StringComparison.Ordinal)) return null;
            string code = line.Substring(FailureLogPrefix.Length);
            return code.Length <= 64 && code != "active" && code != "pending" && SafeError(code) == code ? code : null;
        }

        // Keep startup details on the existing log channel. The fixed fields
        // contain only milestones, readiness and counters. Empty fields mean
        // unobserved values. Device strings and health JSON stay local.
        public static string StartupLogLine(string failure, uint? phase, uint? phaseElapsedMs, bool inputReady,
            ulong acceptedVideo, ulong acceptedAudio, ulong? sdkAcceptedVideo, ulong? sdkAcceptedAudio) =>
            FormattableString.Invariant($"{StartupLogPrefix}{SafeError(failure)}|{phase}|{phaseElapsedMs}|{(inputReady ? 1 : 0)}|{acceptedVideo}|{acceptedAudio}|{sdkAcceptedVideo}|{sdkAcceptedAudio}");

        public static string ReadStartupLogLine(string line, string failure)
        {
            if (failure == null || line == null || line.Length > 256 || !line.StartsWith(StartupLogPrefix, StringComparison.Ordinal)) return null;
            var fields = line.Substring(StartupLogPrefix.Length).Split('|');
            if (fields.Length != 8 || fields[0] != failure || SafeError(failure) != failure
                || (fields[3] != "0" && fields[3] != "1")
                || !ReadNumber(fields[2], out ulong? elapsedMs) || elapsedMs > uint.MaxValue
                || !ReadNumber(fields[4], out ulong? video) || !video.HasValue
                || !ReadNumber(fields[5], out ulong? audio) || !audio.HasValue
                || !ReadNumber(fields[6], out ulong? sdkVideo) || !ReadNumber(fields[7], out ulong? sdkAudio)) return null;

            // Match STARTUP_* in the native ABI. The last observed milestone
            // can precede the point that actually failed.
            string milestone = fields[1] switch {
                "" => "No native startup milestone was observed",
                "1" => "Native worker started",
                "2" => "GStreamer initialized",
                "3" => "Media pipeline created",
                "4" => "Media pipeline began entering PLAYING",
                "5" => "Media pipeline returned from entering PLAYING",
                "6" => "Capture input became ready",
                "7" => "SDK accepted its first frame",
                _ => null
            };
            if (milestone == null || (fields[1].Length == 0 && elapsedMs.HasValue)) return null;
            string when = elapsedMs.HasValue ? FormattableString.Invariant($" at {elapsedMs} ms") : "";
            string readiness = fields[3] == "1" ? "ready" : "unavailable";
            string sdkVideoCount = sdkVideo?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            string sdkAudioCount = sdkAudio?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            return FormattableString.Invariant($"{milestone}{when}. Native input was {readiness} at failure. Native inputs accepted video {video}, audio {audio}. SDK accepted video {sdkVideoCount}, audio {sdkAudioCount}.");
        }

        private static bool ReadNumber(string field, out ulong? value)
        {
            value = null;
            if (field.Length == 0) return true;
            if (!ulong.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed)) return false;
            value = parsed;
            return true;
        }

        // Preserve the public RecordingSessionClient entry point while keeping
        // the shared diagnostic vocabulary independent of session/network code.
        public static string SanitizeTicketFailure(string code)
        {
            switch (code) {
                case "ticket_invalid_request": case "ticket_invalid_handle": case "ticket_rejected": case "ticket_invalid_response":
                case "ticket_timed_out": case "ticket_cancelled": case "ticket_disposed": case "ticket_too_many_requests":
                case "admission_consumer_failed": case "ticket_consent_required": case "ticket_unavailable": return code;
                default: return "ticket_unavailable";
            }
        }
        // Diagnostic-only issuer vocabulary. These codes must not change retry,
        // authentication, admission or quota decisions in RecordingSessionClient.
        public static bool IsIssuerLimitCode(string code)
        {
            switch (code) {
                case "issuer_busy": case "admission_capacity": case "admission_rate":
                case "session_quota": case "authorization_rate": return true;
                default: return false;
            }
        }
        public static string SafeError(string code, bool proof = false)
        {
            if (code == null) return null;
            if (IsIssuerLimitCode(code)) return code;
            // Codes only, never HTTP responses, native exception text or Steam
            // tickets/temporary credentials. Unknown future failures stay opaque.
            switch (code) {
                case "consent_required": case "invalid_build": case "credential_unavailable": case "invalid_clock":
                case "admission_exhausted": case "admission_unavailable": case "authorization_unavailable": case "consumer_failed":
                case "issuer_unavailable": case "recording_disabled": case "ticket_unavailable": case "admission_denied":
                case "log_quota": case "log_authorization_unavailable": case "close_unavailable":
                case "native_missing": case "native_load_failed": case "native_abi_mismatch": case "native_unavailable":
                case "native_clock_capability_mismatch": case "native_clock_failed": case "native_create_failed": case "native_status_failed":
                case "native_clock_enable_failed": case "native_created_clock_not_empty": case "native_created_not_empty": case "native_stop_failed":
                case "native_smoke_failed": case "native_credential_size": case "native_authorization_rejected": case "native_admission_deadline":
                case "native_video_degraded": case "native_video_ended": case "native_video_unavailable":
                case "native_cancelled": case "native_initialization_failed": case "native_startup_timeout":
                case "native_media_failed": case "native_byte_limit": case "native_flush_timeout":
                case "native_credentials_failed": case "native_retirement_failed":
                case "compression_failed": case "post_failed": case "drain_timeout": case "timing_unavailable":
                case "steam_unavailable": case "unexpected_steam_owner": case "proof_start_failed": case "proof_tick_failed":
                case "proof_output_required": case "fresh_private_output_required": case "unexpected_game_initializer":
                case "meta_guard_failed": case "live_provider_missing": case "offline_arguments_only": case "invalid_proof_arguments":
                case "interactive_consent_required": case "live_player_only":
                case "recording_start_failed": case "recording_unavailable": case "steam_app_context_unavailable":
                case "initialization_timeout": case "session_unavailable": case "capture_unavailable":
                case "native_external_abi_mismatch": case "native_external_enable_failed": case "native_external_status_failed":
                case "native_external_drain_failed": case "native_module_mismatch": case "native_export_missing":
                case "gpu_readback_unsupported": case "gpu_readback_unavailable": case "gpu_capture_unavailable":
                case "audio_format_unsupported": case "audio_configuration_changed": case "audio_block_invalid":
                case "audio_clock_mismatch": case "multiple_audio_listeners": case "media_input_unavailable":
                case "graphics_api_unsupported": case "game_view_size_unsupported":
                case "fresh_ticket_required": case "active": case "pending": case "opaque_response": case "transport_error":
                case "missing_response": case "valve_error": case "missing_params": case "result_not_ok": case "missing_steamid":
                    return code;
                default: return SanitizeTicketFailure(code) == code ? code : proof ? "proof_unavailable" : "recording_unavailable";
            }
        }
    }
}
