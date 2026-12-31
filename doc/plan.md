# V2 configuration validation reference

The [JSON Schema](padx-configuration-v2.schema.json) describes the document shape and field ranges. The [example](padx-configuration-v2.example.json) illustrates a complete document. PadX also checks relationships across fields in `ConfigurationValidator`. For file recovery see [configuration compatibility](configuration-compatibility.md).

## Cross-field rules

- Use unique profile IDs and unique zone IDs within a profile. Comparisons ignore case. The default profile is enabled and unconditional. An application profile has at least one matching rule. Use executable basenames or supported packaged application IDs.
- Rectangles have positive dimensions and fit inside the normalized unit square. Coordinates start at the top left. The first enabled containing zone wins, including on a shared boundary.
- Keep each gesture and direction combination unique within its zone. A directional slide must follow the long axis. Square zones use the horizontal axis. An explicit disabled direction suppresses the shared binding. Other gestures use the directionless form.
- Match the action settings to the action type. Minimum cannot exceed maximum. Level sensitivity inherits from the binding, zone, profile, global settings and finally the built-in default, in that order.

## File boundaries

Local V1 and V2 input is limited to 16 MiB, a JSON depth of 32 and 500,000 tokens. Portable `.padx` files use strict UTF-8 V2 JSON without a preset envelope. Sharing applies additional limits from `PortableConfiguration`.

| Shared document | Maximum |
| --- | ---: |
| File size | 4 MiB |
| Depth below root | 20 |
| JSON values | 100,000 |
| Application profiles | 256 |
| Rules and zones per profile | 256 each |
| Bindings per zone | 8 |
| String length in UTF-16 units | 512 |
| Property name length | 64 |

Reject duplicate or unknown keys, computed fields, malformed collections, control characters and bidirectional text overrides. Review never runs a binding. The desktop confirms the reviewed proposal against the original snapshot before applying it. See the [developer guide](development.md) for the transaction and Reader handoff.
