import { type ReactNode } from "react"
import { type RadioTuner } from "@/api/client"

/** The programs on other devices that share a radio. */
export type RadioProgram = NonNullable<RadioTuner["program"]>

export const RADIO_PROGRAMS: RadioProgram[] = [
  "RtlTcp",
  "SpyServer",
  "SoapySdr",
]

/** In Add ▾, the name of a new one, and what to do on that device: each step with a line under it. */
export const RADIO_SERVERS: Record<
  RadioProgram,
  { title: string; name: string; steps: [ReactNode, ReactNode][] }
> = {
  RtlTcp: {
    title: "RTL-TCP server",
    name: "RTL-TCP",
    steps: [
      [
        <>
          Install <code>rtl-sdr</code> on that device
        </>,
        <>
          On Debian, Ubuntu or a Raspberry Pi:{" "}
          <code>sudo apt install rtl-sdr</code>
        </>,
      ],
      [
        <>
          Plug the stick in, and run <code>rtl_tcp -a 0.0.0.0</code>
        </>,
        "It has no password, so use it only in your home network.",
      ],
      [
        "Use a network cable",
        "It sends about 33 Mbit/s while someone listens. Wi-Fi often can't keep that up.",
      ],
    ],
  },
  SpyServer: {
    title: "SpyServer",
    name: "SpyServer",
    steps: [
      [
        "Download SpyServer from airspy.com on that device",
        "For an Airspy or an RTL-SDR stick.",
      ],
      [
        <>
          Set <code>list_in_directory = 0</code> in{" "}
          <code>spyserver.config</code>, and run it
        </>,
        "Otherwise it is in a public list on the internet. It has no password, so use it only in your home network.",
      ],
      [
        "Use a network cable",
        "It sends 40 Mbit/s or more while someone listens. Wi-Fi often can't keep that up.",
      ],
    ],
  },
  SoapySdr: {
    title: "SoapySDR server",
    name: "SoapySDR",
    steps: [
      [
        <>
          Install <code>soapyremote-server</code> on that device
        </>,
        <>
          On Debian, Ubuntu or a Raspberry Pi:{" "}
          <code>sudo apt install soapyremote-server soapysdr-module-all</code>
        </>,
      ],
      [
        "Plug the radio in",
        "The server runs by itself. It has no password, so use it only in your home network.",
      ],
      [
        "Use a network cable",
        "It sends 33 Mbit/s or more while someone listens. Wi-Fi often can't keep that up.",
      ],
    ],
  },
}
