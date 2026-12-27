# Install guide

Records your whole avatar in VRChat (body, physbones, face) as colored squares on your screen, so Blender can turn the video back into animation. No coding needed.

**Contents:** [Before you start](#before-you-start) · [Clean reinstall](#clean-reinstall) · [1. Add it to Unity](#1-add-it-to-unity) · [2. Set up the avatar](#2-set-up-the-avatar) · [3. Upload](#3-upload) · [4. Check it in VRChat](#4-check-it-in-vrchat) · [5. Record](#5-record) · [Several people](#recording-several-people) · [6. Import into Blender](#6-import-into-blender) · [Troubleshooting](#troubleshooting)

> [!WARNING]
> This is a work in progress. Back up your Unity project first (in the Creator Companion, open the menu next to your project and make a backup).

## Before you start

- **Use your real avatar, not a VRCFury test copy.** If the object is named `VRCF Test Copy for ...`, it's the wrong one. VRCFury's own warning says not to upload test copies and that changes made to them are lost, so a ShaderMotion setup made on one can break or disappear. If you want a spare to experiment on, select your real avatar and press **Ctrl+D** instead.
- **Put on everything you want to wear first.** Suits, clothes and accessories (including their VRCFury components, like Armature Link) should already be on the avatar. If you add something later, redo [step 2](#2-set-up-the-avatar).
- **Update VRCFury and the VRChat SDK together.** An old VRCFury with a new SDK can stop the project from compiling.

First time installing? Skip to [step 1](#1-add-it-to-unity).

## Clean reinstall

Deleting the ShaderMotion folder is not enough, because part of the setup lives on the avatar. Do these in order:

1. Select your avatar. On **Blend Shape Settings**, click **Restore original meshes**. If it's grayed out, there's nothing to restore.
   **Do this before deleting anything**, or the face mesh can go missing.
2. Remove the **Blend Shape Settings** and **Generic Bone Settings** components (**⋮ → Remove Component**).
3. In the Hierarchy, open the avatar and delete the objects named `Recorder` and `SMVRCA` (and `Player`, if it's there).
4. In the Project window, find the folder with your avatar's FBX and delete the `auto` folder inside it. **If you still have old recordings you want to import, copy the `.shadermotion.json` files out first.** Each video needs its own.
5. Save the scene, close Unity, and delete the old ShaderMotion folder from `Assets`.

You can leave the old ShaderMotion entries in your expressions menu, parameters and FX controller. Setting up again updates them instead of adding duplicates.

## 1. Add it to Unity

1. On the [main page](https://github.com/UbootVRC/ShaderMotion-Plus), click **Code → Download ZIP** and unzip it.
2. In your Unity project's `Assets` folder, make a new folder called `ShaderMotion`.
3. Copy these four folders from the ZIP into it:
   - `Material`
   - `Script`
   - `Shader`
   - `VRC_Avatar_Addon`
4. Open the project in Unity and wait for it to finish loading. The Console shouldn't show any red errors.

You don't need `VRC_World_Addon` or `Example`. Keep the ZIP's `Blender~` folder for [step 6](#6-import-into-blender).

## 2. Set up the avatar

Click your avatar's main object in the Hierarchy (the one with **Animator** and **VRC Avatar Descriptor**).

1. **Choose the bones.** Click **Add Component**, add **Generic Bone Settings**, then click **Add PhysBone chains**. The bone count should go up. This includes physbones on suits and clothes.
2. **Choose the face shapes.** Add **Blend Shape Settings**.
   - Check that **Mesh** is the mesh that has your **face**, not the suit.
   - Click **Add Face tracking** (skip it if your avatar has no face tracking).
   - Click **Add Visemes and blink**.
3. **Build the recorder.** On the **Animator** component, click **⋮ → SetupAvatar**. In the window that opens, click **Setup Motion Recorder**.
4. **Add the in-game menu.** In the same window, click **Setup Animator**.
5. **Check it.** Look at the avatar again:
   - Blend Shape Settings says **probe mesh in place (ready to record)** next to your face mesh.
   - The avatar has new objects called `Recorder` and `SMVRCA`.
6. Save the scene (**Ctrl+S**).

**If you change the outfit, the bone list or the face shapes later**, click **Setup Motion Recorder** and then **Setup Animator** again, and upload again. Otherwise the video and the Blender file won't match.

## 3. Upload

Upload the **original avatar** from **VRChat SDK → Show Control Panel**, like you normally would. VRCFury runs by itself during the upload, so you don't need to make a test copy.

This replaces the version you have online. To keep that one, click **Detach** in **Pipeline Manager** first, and it uploads as a separate avatar.

## 4. Check it in VRChat

1. Join a **private world in desktop mode**. Other people may be able to see the squares.
2. Open your expressions menu and choose **ShaderMotion → Record**. If you don't see it, look under **More**.
3. Close the menu and look at the VRChat window:

| Where | What it is | How to test it |
|---|---|---|
| Left edge of the screen | Body and physbones | Walk, crouch, spin or jump |
| The last few columns of that same block, on its right side | Face | Unmute and talk, or wait for a blink |

Mostly gray face squares are normal while your face is still. The red targets on the ground are normal too. The squares don't show up in mirrors or VRChat camera photos.

**If no squares on the right side of the block change when you talk or blink, stop here** and see [Troubleshooting](#troubleshooting). The recording won't have any face data.

(Avatars uploaded before December 26, 2026 have the face in a separate strip near the right edge of the screen instead.)

## 5. Record

1. Make VRChat **fullscreen**. A title bar or black borders will throw off the squares.
2. In OBS, capture only VRChat and make it fill the whole canvas. Use **60 fps** and **1280x720 or higher**.
3. Turn on **Record**, close the menu, and start with a short 10 second test.

Don't crop the video or add borders to it afterwards.

## Recording several people

> [!NOTE]
> This is new. It works in automated tests in Unity and Blender, but nobody has tried it in VRChat yet.

There are two ways:

- **Everyone records their own screen (best quality).** Everybody stays on P1 and films with **RecordOther** off. Your own screen has your exact movement. On someone else's screen, your body arrives over the network and your physbones are simulated again there.
- **One person films everybody.** Easier to line up, because it's all one video. That's what the rest of this section is about.

**Before the shoot**, everyone needs this version of ShaderMotion on their avatar. If you set yours up before December 26, 2026, replace the `ShaderMotion` folder in `Assets` with the new one, click **Setup Motion Recorder** and then **Setup Animator**, and upload again.

**How many people fit** depends on how much each avatar records. **Blend Shape Settings** and **Generic Bone Settings** show it as "Uses 13 of the video's 40 columns":

| People | Biggest size for each |
|---|---|
| P1 + P2 | 20 columns each |
| P1 + P2 + P3 | 13 columns each |
| P1 + P2 + P3 + P4 | P1 and P2: 13 columns. P3 and P4: 7 columns |

Too big? Remove bones or face shapes you don't need from the two lists, then set up and upload again.

**In VRChat**

1. Go to a private world. The person filming needs everyone's avatar fully shown (shaders and animations on in the safety settings).
2. Everyone picks a **different** player in **ShaderMotion → Multiplayer**: P1, P2, P3 or P4.
3. To line up positions, everyone stands on the same spot facing the same way, one after another, and uses **Calibrate** there.
4. Everyone turns on **Record**. The person filming also turns on **Multiplayer → RecordOther**.
5. Check that every player has their own block of squares: P1 on the left edge, P2 on the right edge, P3 and P4 in the middle. Stay within about 8 meters of the person filming, or your squares can disappear.

**In Blender**, import the same video once per person: select that person's armature and choose **their** manifest. The importer finds which player it is. If two people use the same avatar, set **Player** yourself.

## 6. Import into Blender

**One-time setup**

1. Install ffmpeg by running this in PowerShell, then restart Blender:

   ```powershell
   winget install Gyan.FFmpeg
   ```

2. Open the `Blender~` folder from the ZIP and zip the `shadermotion_import` folder inside it.
3. In Blender, go to **Edit → Preferences → Add-ons → Install from Disk**, pick that new zip, and turn on **ShaderMotion Import**. On Blender 4.2 and newer, **Install from Disk** is in the **⌄** menu at the top right.

**For each video**

1. Open the Blender file or FBX of the **same avatar**, in its normal rest pose, and select its armature.
2. Go to **File → Import → ShaderMotion Video** and click your video.
3. In the panel on the side, set **Manifest** to the file ending in `Recorder.shadermotion.json`. It's in the `auto` folder next to your avatar's FBX in the Unity project.
4. Leave **Player** on **Find automatically**, unless two people in the video use the same avatar.
5. Click **Import ShaderMotion Video**.

Tested on Blender 2.93, 4.3, 4.5 and 5.3.

## Troubleshooting

**The face squares are missing in VRChat**
1. Make sure you set up and uploaded the original avatar, not a `VRCF Test Copy for ...`.
2. Select the original avatar in Unity. Blend Shape Settings should say **probe mesh in place** and show your face mesh, not the suit. If it says **still the original mesh**, click **Setup Motion Recorder**, then **Setup Animator**, and upload again.
3. If you use Avatar Optimizer or d4rkAvatarOptimizer, take it off for a test upload. They rebuild meshes and can remove the face data.
4. Still missing? Upload once with the suit and once without it, changing nothing else but redoing step 2 each time. Whether only the suit version breaks is really useful to know.

**The squares are always on, or P1 to P4 do nothing**
- **Setup Animator** didn't finish, so the menu isn't connected to anything. If you saw the error `TargetException: Non-static method requires a target`, download the newest version, replace the `ShaderMotion` folder in `Assets`, click **Setup Motion Recorder** and then **Setup Animator** again, and check that the Console shows no new red errors before uploading.

**No squares at all**
- Check that **Record** is on.
- Check that the avatar in Unity has both `Recorder` and `SMVRCA`. If not, redo **Setup Motion Recorder** and **Setup Animator**.

**Blender says the layout doesn't match**
- The recorder was rebuilt after that video was uploaded or recorded, or the manifest belongs to another avatar. The message names the file to pick, ending in `.layout-XXX.shadermotion.json`.

**Blender says there's no blendshape data**
- The face squares were missing or never changed in the video. See the first item.

**Blender says none of the players match**
- The manifest belongs to someone else in the video, or another player's squares cover this one. The message lists who it found.

**Blender says two players overlap**
- Their avatars record too much to share one video. See [Recording several people](#recording-several-people).

**Someone's face squares don't follow P1 to P4**
- Their avatar still has the old setup. Click **Setup Motion Recorder**, then **Setup Animator**, and upload again.

**The face mesh disappeared in Unity**
- The `auto` folder was deleted before restoring the mesh. Select the face mesh, right-click **Mesh** on its Skinned Mesh Renderer and choose **Revert**, then do the same for **Materials**. If there's no Revert, use your backup.

**Red errors after updating the VRChat SDK**
- Update VRCFury too. If the Creator Companion doesn't offer a new version, add VRCFury's repository from [vrcfury.com](https://vrcfury.com) first.

### Asking for help

Please send:
1. A screenshot of the **whole VRChat window** with Record on
2. A screenshot of **Blend Shape Settings** in Unity
3. The name of the object you uploaded, exactly as it appears in the Hierarchy
4. The exact text of any Blender warning
