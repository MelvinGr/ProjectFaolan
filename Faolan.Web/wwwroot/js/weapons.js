// Held weapons for the character viewer. The server names each held item and the attractor (a skeleton bone plus an
// offset) the client hangs it from when drawn and when put away (/api/character/{id}/weapons, AttractorTable); this
// loads each item's own model and parents it to that bone, so it follows the pose and the animation. The viewer's
// state for a canvas is reached through window.__faolanStates, set by viewer.js.
import * as THREE from "three";
import { GLTFLoader } from "three/addons/loaders/GLTFLoader.js";

const loader = new GLTFLoader();
const Deg = Math.PI / 180;

function stateOf(canvasId)
{
	return window.__faolanStates?.get(canvasId);
}

// The attach point's frame under its bone: the attractor's offset and rotation (degrees, XYZ) in bone space. A rig
// without that bone leaves the item unplaced, and says so, since nothing else would show why a weapon is missing.
function place(holder, model, attractor, mount)
{
	const bone = model.getObjectByName(attractor.bone);
	if (!bone)
	{
		console.warn(`weapons: item ${mount.itemId} (${mount.slot}) has no bone ${attractor.bone} on this rig`);
		return false;
	}

	const [tx, ty, tz] = attractor.translation;
	const [rx, ry, rz] = attractor.rotationDegrees;
	holder.position.set(tx, ty, tz);
	holder.rotation.set(rx * Deg, ry * Deg, rz * Deg, "XYZ");
	bone.add(holder);
	return true;
}

// Load and attach the character's held items. `hidden` lists the paper-doll slot labels the viewer has toggled off.
// Returns how many were placed. Call after each viewer.show(), which replaces the model.
export async function attachWeapons(canvasId, characterId, drawn, hidden)
{
	const state = stateOf(canvasId);
	if (!state?.model)
		return 0;

	const model = state.model;
	state.weaponMounts = [];
	state.weaponsDrawn = !!drawn;
	const skip = new Set(hidden ?? []);
	let mounts;
	try
	{
		const res = await fetch(`/api/character/${characterId}/weapons`);
		mounts = res.ok ? await res.json() : [];
	}
	catch
	{
		mounts = [];
	}

	let placed = 0;
	for (const mount of mounts)
	{
		if (skip.has(mount.slot))
			continue;

		let gltf;
		try
		{
			gltf = await loader.loadAsync(`/api/item/${mount.itemId}/model.glb`);
		}
		catch (e)
		{
			console.warn(`weapons: item ${mount.itemId} (${mount.slot}) model did not load`, e);
			continue;
		}

		// The model may have been replaced while the item loaded; attach only to the one still shown.
		if (state.model !== model)
			return placed;

		const holder = new THREE.Group();
		holder.name = `weapon:${mount.slot}`;
		holder.add(gltf.scene);
		if (place(holder, model, state.weaponsDrawn ? mount.drawn : mount.sheathed, mount))
		{
			state.weaponMounts.push({ holder, mount });
			placed++;
		}
	}

	return placed;
}

// Move every attached item to its drawn or put-away attach point.
export function setWeaponsDrawn(canvasId, drawn)
{
	const state = stateOf(canvasId);
	if (!state?.model || !state.weaponMounts)
		return;

	state.weaponsDrawn = !!drawn;
	for (const { holder, mount } of state.weaponMounts)
	{
		holder.removeFromParent();
		place(holder, state.model, state.weaponsDrawn ? mount.drawn : mount.sheathed, mount);
	}
}
