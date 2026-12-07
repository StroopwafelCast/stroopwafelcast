import type { Schemas } from "@/api/client"

type Encoder = Schemas["TranscodeEncoder"]

/** "NVENC · RTX 2080 SUPER", "VAAPI · Intel graphics": the GPU a transcode runs on, or null for the CPU or unknown. */
export function gpuLabel(
  encoder: Encoder | undefined,
  device: string | null | undefined,
): string | null {
  if (encoder === "Nvenc") return `NVENC${device ? ` · ${device}` : ""}`
  if (encoder === "Vaapi") return `VAAPI${device ? ` · ${device}` : ""}`
  return null
}

/** An entry in the choice of what converts video: "NVIDIA · GTX 1050", "Intel graphics", "Processor". */
export function hardwareOptionLabel(option: Schemas["TranscodeOption"]): string {
  if (option.encoder === "Nvenc")
    return `NVIDIA${option.device ? ` · ${option.device}` : ""}`
  if (option.encoder === "Vaapi") return option.device ?? "Intel/AMD graphics"
  return "Processor"
}
