# AIVA AR for Android

This Unity project places AIVA's VRM avatar in an Android ARCore scene. The avatar is anchored in world space during the current AR session.

## Current milestone

- Android-only Unity project using AR Foundation and Google ARCore.
- Loads the existing `Grace.vrm` model at runtime.
- Tap a detected floor to place or move the avatar.
- AIVA breathes, blinks, glances around, and occasionally waves automatically. The **Wave** and **Turn** buttons trigger actions on demand.
- The avatar is attached to an ARCore anchor for the current tracking session.

Persistent recognition of the exact lab corner after fully closing the app will use an image marker mounted near that corner. That is the next milestone; a plain saved coordinate is not reliable because ARCore creates a new origin in each session.

## Open and build

1. Install Unity Hub and Unity 6, including **Android Build Support**, **Android SDK & NDK Tools**, and **OpenJDK**.
2. Open this repository's root directory as a Unity project.
3. Let Unity resolve the AR Foundation, ARCore, and UniVRM packages.
4. Run **AIVA AR > Configure Android and Create Scene** from Unity's menu.
5. Open **Edit > Project Settings > XR Plug-in Management > Android** and enable **ARCore**.
6. Connect an ARCore-supported Android phone with USB debugging enabled.
7. Use **File > Build Profiles**, select Android, then **Build and Run**.

The first launch needs camera permission. Move the phone slowly over a well-lit, textured floor. Cyan outlines show tracked horizontal surfaces, and a cyan ring appears when the center of the camera view points at one. Tap inside an outline to place AIVA. Tap **Place / Move** to show the indicators again and choose a new position.

## Chat with Grace and mirror WebUI replies

1. Open the Telepathy WebUI from your phone's browser to confirm that the phone can reach its HTTPS address. Use the existing trusted HTTPS endpoint, such as [Tailscale Serve](https://tailscale.com/kb/1312/serve).
2. In the AR app, tap **Telepathy HTTPS address**, enter that same address, and tap **Connect**. Place AIVA if you haven't already.
3. Tap **Type a message…**, enter text with the phone keyboard, close the keyboard, and tap **Send**. Replies stream into the scrollable panel and animate her mouth. Messages sent from the WebUI also appear here. Tap **Disconnect** to stop listening.

The app sends text through the WebUI’s `/api/telepathic/send` endpoint and subscribes to the same response topic as the WebUI. Both clients share the existing conversation backend. The mouth movement follows streamed text and approximates speaking. Audio and timing data for lip sync are not part of that stream. Use an endpoint you control, since the response topic carries live chat text.

## Project layout

- `Assets/StreamingAssets/Grace.vrm`: AIVA's runtime model.
- `Assets/AivaAR/Scripts/AivaArApp.cs`: AR session, placement, and controls.
- `Assets/AivaAR/Scripts/AivaChamber.cs`: procedural tube and liquid.
- `Assets/AivaAR/Scripts/AivaVrmLoader.cs`: Android-safe VRM loading.
- `Assets/AivaAR/Scripts/AivaActionController.cs`: floating and actions.
- `Assets/AivaAR/Scripts/AivaReplyStream.cs`: read-only subscription to Telepathy replies.
- `Assets/AivaAR/Editor/AivaArProjectSetup.cs`: Android and scene setup.


## Placement and movement controls

- Placement locks after the first successful tap. Use **Place / Move** to choose another spot.
- Adjust **Height** between 1.4 and 2.1 metres before placement; 1.7 metres is the default. Height locks after placement. Use **Place / Move** to adjust it again.
- Hold the **eight-direction D-pad** to drive relative to AIVA’s facing direction: up/down move forward/backward, left/right turn, and diagonals combine moving and turning. Release or hold the centre **STOP** cell to stop. Movement stays within the selected tracked surface.
- Walking uses a basic procedural leg animation. Detected planes do not identify furniture or obstacles.
- The avatar hides and movement stops if session or anchor tracking is lost. Scan textured surroundings slowly to recover tracking. ARCore anchors can still drift as the room map is refined; this is not persistent placement across app restarts.

Tracking must remain stable for two seconds before placement or recovery. The status shows ARCore’s failure reason when tracking is limited. Use **Reset AR** to discard the current map and start scanning again; this clears the current placement.

## Cube tracking baseline

The app starts in **Cube test** mode. It loads no VRM and does not connect to chat. Once AR camera tracking is ready, tap anywhere in the camera view to anchor a fixed **20 cm cube** 1.5 metres along that camera ray. Cube mode needs no floor or plane detection, and the cube may float in space by design. Move slowly sideways and around it: perspective changes are normal, but it should remain in the same physical location. The panel reports camera-to-anchor distance and tracking state. Use **Reset AR** to start a new scan, or **Show Grace** to compare the avatar at the same anchor (use **Place / Move** to put her on a detected floor afterward). The avatar controls include **Cube test** to switch back.

This tests our existing camera/anchor implementation without the avatar; it is not an independent official AR Foundation sample. If the cube drifts too, the next comparison should use an official sample to distinguish device/environment issues from our AR rig.

Cube diagnostics log camera input binding availability, camera position, anchor position changes over two-second samples, scale, and tracking failures. These are AR-coordinate measurements, not an independent measurement of real-world drift.
