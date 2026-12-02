# Logging

Shows the console's log as it arrives and saves each session to `%APPDATA%\WiiU-Unity-Tools\Logs\<date>-usb.log` or `-tcp.log`. It keeps running while other pages are shown.

| Connection | For | Setup |
|---|---|---|
| **USB serial** | a CAT-R or CAT-DEV with its USB serial cable | Uses the CAT-R tools' port and baud rate when they're installed, and shares their serial service when it runs. Otherwise choose the COM port and baud rate (57600 is usual). |
| **Network (TCP)** | a console running Aroma | Turn on **Aroma Base Plugin > Debug > Enables logging and shell access via TCP**, and let the app through the Windows firewall. The app broadcasts on UDP 4445 until the console connects on TCP 7965. |

**Filter**, **Follow**, **Clear**, **Save…** (what the filter shows) and **Open folder**. The box at the bottom sends a line: a COS shell command over USB, or a plugin command over TCP.
