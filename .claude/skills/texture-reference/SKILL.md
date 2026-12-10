---
name: texture-reference
description: >-
  Says which texture-set slot of a Skyrim SE mesh shape the game reads and what it holds (diffuse, normal, glow,
  height, face detail, environment, mask, tint, specular, backlight, True PBR maps), from the shape's shader type,
  flags and True PBR bit, with the engine source behind each rule. Use before calling a texture missing, wrong or
  harmless, before naming a slot, and when mapping a texture-set record's TX00-TX07 fields to mesh slots. A path in
  a slot the shader never reads is inert, so this decides whether a finding is real. Also names the DDS formats
  NifScan says SSE does not support (R5G6B5 and X1R5G5B5), for judging a texture's format.
compatibility: Requires the houseCARL MCP server and a configured Mod Organizer 2 instance.
---

# Texture reference

## What this skill answers

A Skyrim SE mesh shape names up to nine texture paths, in fixed slots 0 to 8. The slot number alone does not say
what the game does with a path: the shape's **shader type** picks the material, the material decides which slots it
loads, and some **flags** turn a slot on. A path in a slot the material never loads does nothing, whether the file
exists or not. So "this mesh names a texture nothing provides" is a real problem only when the slot is read.

The table below is the one houseCARL's slot labels come from. Each slot is one of:

- **a name** (`Diffuse`, `Detail`, `Environment`, ...): the shader reads it, and that is what it holds;
- **not read**: the shader never loads it; a path there is inert;
- **unsettled**: no source settles whether it is read (most often a flag set without the shader type that uses it,
  where what the engine does is open). Say it is unsettled; do not guess either way.

Types and flags are spelled as NiflySharp names them: shader types `Default`, `GlowShader`, `FaceTint`,
`MultiLayerParallax`, ..., as a mesh's shader section prints them; flags `SLSF1.<name>` and `SLSF2.<name>` (nif.xml's
bit names), where the shader section prints the bare `<name>` on its `SLSF1 0x...:` or `SLSF2 0x...:` line.

## The slot table

<!-- generated:texture.slots -->
| Slot | nif.xml name | Read as (first match wins, before Unsettled when) | Unsettled when | True PBR |
|---|---|---|---|---|
| 0 | Diffuse | **Diffuse**, on every shader type (NK 656-669) | — | same |
| 1 | Normal/Gloss | **Normal**, on every shader type (NK 656-669) | — | same |
| 2 | Glow / Skin / Hair / Rim light | **GlowMap** when type `GlowShader` (NK 352; CL Glowmap material); **SoftLighting** when flag `SLSF2.Soft_Lighting` (NK 627-630; CL Base rimSoftLighting); **RimLighting** when flag `SLSF2.Rim_Lighting` (NK 627-630; CL Base rimSoftLighting) | flag `SLSF2.Glow_Map`: the Glow_Map flag without the Glow shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type; nifly needs type and flag) | Emissive |
| 3 | Height/Parallax | **Height** when type `Parallax` or `ParallaxOcc` (NK 360, 404; CL Parallax and ParallaxOcc height); **Detail** when type `FaceTint` (NK 369; CL Facegen detail; NX FaceTint Detail(TS4)) | flag `SLSF1.Parallax`: the Parallax flag without a parallax shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type; NX marks the flag Unused?); flag `SLSF1.Parallax_Occlusion`: the Parallax_Occlusion flag without a parallax shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type); flag `SLSF1.Facegen_Detail_Map`: the Facegen_Detail_Map flag without the Face Tint shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type) | Displacement |
| 4 | Environment | **Environment** when type `EnvironmentMap` or `EyeEnvmap` or `MultiLayerParallax` (NK 337, 518, 559; CL Envmap, Eye and MultiLayerParallax env) | type `Snow` or `SparkleSnow`: Community Shaders declares slots 4 and 5 under snow, but the snow material holds no texture (CS Lighting.hlsl 453-456; CL Snow material); flag `SLSF1.Environment_Mapping`: an environment flag without an environment-mapped shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type; nifly needs type and flag); flag `SLSF1.Eye_Environment_Mapping`: an environment flag without an environment-mapped shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type); flag `SLSF2.Multi_Layer_Parallax`: the Multi_Layer_Parallax flag without its shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type) | not read |
| 5 | Environment Mask | **EnvironmentMask** when type `EnvironmentMap` or `EyeEnvmap` or `MultiLayerParallax` (NK 338, 519, 560; CL Envmap, Eye and MultiLayerParallax envMask) | type `Snow` or `SparkleSnow`: Community Shaders declares slots 4 and 5 under snow, but the snow material holds no texture (CS Lighting.hlsl 453-456; CL Snow material); flag `SLSF1.Environment_Mapping`: an environment flag without an environment-mapped shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type; nifly needs type and flag); flag `SLSF1.Eye_Environment_Mapping`: an environment flag without an environment-mapped shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type); flag `SLSF2.Multi_Layer_Parallax`: the Multi_Layer_Parallax flag without its shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type) | RMAOS |
| 6 | Multilayer / Tint | **InnerLayer** when type `MultiLayerParallax` (NK 506; CL MultiLayerParallax layer); **TintMask** when type `FaceTint` (NK 368; CL Facegen tint; NX FaceTint Tint(TS7); on a FaceGen head (facegeom\<plugin>\<00 FormID>.nif) the game replaces this texture at head attach, on the shape a Face-type head part names, with the tint at the head's own key (facetint\<plugin>\<00 FormID>.dds), so that shape's slot string is never drawn: GH FUN_1403bc400, FUN_1403b8bb0) | flag `SLSF2.Multi_Layer_Parallax`: the Multi_Layer_Parallax flag without its shader type: what the engine does when type and flag disagree is open (CL CreateMaterial follows the type) | Features1 |
| 7 | Backlight / Specular | **BacklightMask** when flag `SLSF2.Back_Lighting` (NK 639-643; CL Base specularBackLighting); **Specular** when flag `SLSF1.Specular` and `SLSF1.Model_Space_Normals` (NK 601-617; CS Lighting.hlsl 1406-1408) | flag `SLSF1.Model_Space_Normals`: model-space normals without the Specular flag: the decompiled shader binds slot 7 only with both, Community Shaders declares its sampler under model-space normals alone (NK 601-617; CS Lighting.hlsl 440-482) | Features0 |
| 8 | (unused) | never (CL BSTextureSet.h kUnused08) | — | not read |

Within a row the read rules come first, in order, and the first match names the slot; the Unsettled column applies only when no read rule matches. A slot neither column matches is **not read**: the shader never loads it, so a path there is inert and a missing file there is no fault.

Before the rows, 4 cases decide every slot from 2 to 7:

- **True PBR**: flag `SLSF2.Unused01` on shader type `Default` reads each slot as the True PBR column says (CS TruePBR.cpp 640 (SLSF2 bit 23, engine bit 55 kMenuScreen); TPBR (Default type)). On any other type the slot is unsettled: Community Shaders makes the PBR material from the flag on any type, but the True PBR guide says the type must be Default.
- **type `TreeAnim` or `LODObjects` or `LODObjectsHD` or `Cloud`**: unsettled, because CreateMaterial makes no lighting material for this shader type, so which of slots 2 to 7 it reads is not traced (CL BSLightingShaderMaterialBase.cpp CreateMaterial (null for 12, 13, 15, 17)).
- **type `MultitextureLandscape` or `LODLandscape` or `LODLandscapeNoise` or `MultitextureLandscapeLODBlend`**: unsettled, because a landscape material holds its layers from texture-set records, not from the mesh's slots 2 to 7 (CL BSLightingShaderMaterialLandscape.h).
- **flag `SLSF1.Facegen_Detail_Map` and `SLSF2.Rim_Lighting`**: unsettled, because the stock shader package holds no FaceGen pixel shader with Rim_Lighting, and the Facegen_Detail_Map flag sets the FaceGen technique on any shader type unless a later technique flag replaces it, so the game finds no shader for the pass; Community Shaders compiles one and reads slot 2 as the rim map (SP shaders011.fxp: 0 of 456 FaceGen (technique 4) pixel shaders carry Rim_Lighting; GH 0x1414adfb0 (the technique set from the flags in turn, the type no input: Facegen_Detail_Map sets 4, a later technique flag replaces it, Rim_Lighting adds 0x800), 0x14150c2d0 (the shader lookup answers none for a missing ID)).
<!-- end generated:texture.slots -->

## Texture-set records

<!-- generated:texture.txst -->
A texture-set record's fields map to mesh slots in this order (PG PGMutagen.cs 1264-1271; CL BSTextureSet.h (enum names follow record order); paths are relative to Textures\):

| Record field | Mesh slot |
|---|---|
| TX00 | 0 |
| TX01 | 1 |
| TX02 | 5 |
| TX03 | 2 |
| TX04 | 3 |
| TX05 | 4 |
| TX06 | 6 |
| TX07 | 7 |
<!-- end generated:texture.txst -->

The record's field labels are not mesh slots: TX02 (environment mask) lands in mesh slot 5 and TX05 (environment)
in slot 4. Read a record's slot through this map before applying the table.

## Texture formats

<!-- generated:texture.formats -->
DDS formats NifScan says SSE does not support, by DXGI name or, where Microsoft maps none, D3D9 name: `B5G6R5_UNORM`, `X1R5G5B5` (NS: formats unsupported by SSE, R5G6B5 and others, crash the game; -fixdds converts to R8G8B8 or A8R8G8B8, the only uncompressed formats it calls supported. MSL: R5G6B5 maps to B5G6R5_UNORM; X1R5G5B5 maps to no DXGI format). What such a file does in game is not settled by any engine source.
<!-- end generated:texture.formats -->

## Sources

<!-- generated:texture.sources -->
- **NK**: Nukem9 skyrimse-test, BSLightingShader.cpp (decompiled SE lighting shader: which slot is bound to which register, per technique).
- **CL**: CommonLibSSE-NG, BSLightingShaderMaterial*.h and BSLightingShaderMaterialBase.cpp CreateMaterial (the material class per shader type and its texture members), BSTextureSet.h.
- **CS**: Community Shaders, Lighting.hlsl and TruePBR.cpp / BSLightingShaderMaterialPBR.h (the reimplemented vanilla shader and True PBR).
- **NX**: niftools nif.xml (slot names, shader types, flag bits).
- **PG**: PGPatcher PGMutagen.cs and RecordEdits.cpp (TXST field to NIF slot map).
- **TPBR**: alandtse open-shaders wiki, True PBR (the PBR flag needs the Default shader type).
- **NS**: NifScan v0.3.2 by zilav, Nexus Skyrim 75916 (its checked issues and its -fixdds conversion).
- **MSL**: Microsoft, Legacy formats: map DX9 formats to DX10/DX11 (which DXGI format each D3D9 format maps to, or none).
- **GH**: a static Ghidra decompile of SkyrimSE.exe 1.6.1170 (the head-attach step that loads a FaceGen head's keyed tint; the lighting shader's technique choice from the flags and its shader lookup).
- **SP**: the stock shader package, Skyrim - Shaders.bsa shadersfx\shaders011.fxp, disassembled (which lighting pixel shaders exist per technique and flag set, and which registers each samples).
<!-- end generated:texture.sources -->
