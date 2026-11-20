# Third-Party Notices

SerialHub's original control panel, web gateway, scripts, web UI, command-line
tools, MCP server, documentation, and tests are licensed under the MIT License
in `LICENSE`.

## hub4com / com0com

SerialHub invokes `hub4com.exe` as a separate process to provide the serial and
TCP routing engine.

- Project: com0com, HUB for communications (hub4com)
- Copyright: Copyright (c) 2006-2012 Vyacheslav Frolov
- License: GNU General Public License, version 2 or (at your option) any later
  version (`GPL-2.0-or-later`)
- Upstream: https://sourceforge.net/projects/com0com/
- Project site: https://com0com.sourceforge.net/
- Binary archive used by this repository: `vendor/hub4com-386.zip`
- Binary SHA-256: `98A5FFD853FEE50FF9CC54B7B8C31AC271705C873843A6BA9026C3D0A69BDAAF`
- Complete corresponding source archive: `vendor/hub4com-2.1.0.0-source.zip`
- Source archive SHA-256: `68E2E9FAA92A5B38A6B6DF1DE51545FA71153406312A2930BBEC5348D480A775`
- GPL version 2 text: `vendor/GPL-2.0.txt`

The MIT License does not apply to hub4com, its source files, its binary, or its
wrapper batch files. Their original copyright and GPL terms remain in effect.
The source files under `vendor/hub4com-src/` retain their upstream notices and
are included for convenient browsing; the source ZIP above is the complete
upstream source release corresponding to the bundled 2.1.0.0 binary.

Anyone distributing a SerialHub binary package that contains `hub4com.exe`
must keep the GPL license text, copyright notices, and complete corresponding
source available with that package. SerialHub's release scripts include all
three files in portable and installer distributions.
