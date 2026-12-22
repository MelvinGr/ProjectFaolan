// Hair dynamics for the character viewer. The client swings a character's hair bones (the ponytail, side strands and
// braids) under gravity and the head's motion every frame; its animation clips carry no tracks for them, so without
// this the hair holds its modelled pose and juts out stiffly. Each hair bone chain becomes a verlet rope pinned at
// its root bone: gravity pulls it down, a per-chain stiffness pulls it back toward its modelled shape, segment
// lengths stay fixed, and spheres around the head, neck and upper back keep it out of the body. The bones are then
// re-aimed along the rope, so the skinned hair mesh follows.
import * as THREE from "three";

const Gravity = new THREE.Vector3(0, -9.81, 0);
const Damping = 0.12;
const SubStep = 1 / 120;

// A chain's root bone ("...hair_mid01"); its 02, 03, ... children continue it. The hair carries its own copies of
// these bones under the "hr:" mount (GLTFLoader drops the colon); the body skeleton has same-named bones the hair
// mesh is not skinned to, so the copies are the ones to drive when they exist.
const RootName = /(hair|sidebraid|braid|ponytail)_[a-z]*0?1$/i;

// How strongly each chain holds its modelled shape (fraction of the gap closed per step). The ponytail hangs nearly
// free (matched by eye against the client: it drops from the crown and rests just off the upper back); the strands
// framing the face keep most of their shape.
function stiffnessFor(name)
{
	if (/mid|ponytail/i.test(name))
		return 0.001;
	if (/braid/i.test(name))
		return 0.04;
	return 0.08;
}

export function createHairSim(model)
{
	const bones = [];
	model.traverse(o =>
	{
		if (o.isBone)
			bones.push(o);
	});

	const prefixed = bones.some(b => b.name.startsWith("hr") && RootName.test(b.name));
	const roots = bones.filter(b => RootName.test(b.name) && (!prefixed || b.name.startsWith("hr")));
	if (roots.length === 0)
		return null;

	const chains = roots.map(root =>
	{
		const stem = root.name.replace(/0?1$/, "");
		const list = [root];
		for (let b = root; ;)
		{
			const next = b.children.find(c => c.isBone && c.name.startsWith(stem));
			if (!next)
				break;
			list.push(next);
			b = next;
		}

		// The rope has one point per bone plus the tip: the far end of the hair skinned to the last bone (a ponytail's
		// whole tail hangs off it), or past it by its own segment length when no mesh says otherwise.
		const tip = meshTip(model, list[list.length - 1]) ?? (list.length > 1
			? list[list.length - 1].position.clone()
			: new THREE.Vector3(0, -0.1, 0));
		return {
			bones: list,
			bind: list.map(b => b.quaternion.clone()),
			tipLocal: tip,
			stiffness: stiffnessFor(root.name),
			points: [],
			previous: [],
			rest: [],
			lengths: []
		};
	});

	const byName = name => bones.find(b => b.name === name);
	const colliders = [
		{ bone: byName("rig_bone_Head"), offset: new THREE.Vector3(0, 0.07, -0.01), radius: 0.105 },
		{ bone: byName("rig_bone_Neck"), offset: new THREE.Vector3(0, 0.03, -0.01), radius: 0.07 },
		{ bone: byName("rig_bone_Neck"), offset: new THREE.Vector3(0, -0.1, -0.02), radius: 0.1 },
		{ bone: byName("rig_bone_Spine2"), offset: new THREE.Vector3(0, 0.05, -0.01), radius: 0.13 }
	].filter(c => c.bone);

	const sim = { chains, colliders, settled: false, accumulator: 0 };
	sim.step = dt => step(sim, dt);
	return sim;
}

// Where a bone's hair ends, in the bone's own space: the mean of the farthest fifth of the vertices it mostly moves.
function meshTip(model, bone)
{
	const far = [];
	model.traverse(o =>
	{
		if (!o.isSkinnedMesh)
			return;
		const at = o.skeleton.bones.indexOf(bone);
		if (at < 0)
			return;
		const pos = o.geometry.attributes.position, idx = o.geometry.attributes.skinIndex, wt = o.geometry.attributes.skinWeight;
		const toBone = new THREE.Matrix4().multiplyMatrices(o.skeleton.boneInverses[at], o.bindMatrix);
		for (let v = 0; v < pos.count; v++)
		{
			for (let k = 0; k < 4; k++)
			{
				if (idx.getComponent(v, k) === at && wt.getComponent(v, k) > 0.5)
				{
					far.push(new THREE.Vector3().fromBufferAttribute(pos, v).applyMatrix4(toBone));
					break;
				}
			}
		}
	});
	if (far.length < 3)
		return null;

	far.sort((a, b) => b.lengthSq() - a.lengthSq());
	const top = far.slice(0, Math.max(1, Math.floor(far.length / 5)));
	const tip = top.reduce((sum, p) => sum.add(p), new THREE.Vector3()).divideScalar(top.length);
	return tip.lengthSq() > 0.0004
		? tip
		: null;
}

const tmpA = new THREE.Vector3();
const tmpB = new THREE.Vector3();
const tmpQ = new THREE.Quaternion();
const tmpQ2 = new THREE.Quaternion();

// The chain's modelled pose under the current parent transforms: every bone back at its bind rotation.
function restPose(chain)
{
	chain.bones.forEach((b, i) => b.quaternion.copy(chain.bind[i]));
	chain.bones[0].updateWorldMatrix(true, true);
	chain.rest = chain.bones.map(b => b.getWorldPosition(new THREE.Vector3()));
	const last = chain.bones[chain.bones.length - 1];
	chain.rest.push(chain.tipLocal.clone().applyMatrix4(last.matrixWorld));
}

function collide(sim, p)
{
	for (const c of sim.colliders)
	{
		const centre = tmpA.copy(c.offset).applyMatrix4(c.bone.matrixWorld);
		const away = tmpB.subVectors(p, centre);
		const d = away.length();
		if (d < c.radius && d > 1e-6)
			p.addScaledVector(away, (c.radius - d) / d);
	}
}

function integrate(sim, chain, h)
{
	const pts = chain.points;
	pts[0].copy(chain.rest[0]);
	for (let i = 1; i < pts.length; i++)
	{
		const p = pts[i];
		const v = tmpA.subVectors(p, chain.previous[i]).multiplyScalar(1 - Damping);
		chain.previous[i].copy(p);
		p.add(v).addScaledVector(Gravity, h * h);
		p.lerp(chain.rest[i], chain.stiffness);
	}

	// Fixed segment lengths, root outwards, then keep each point out of the body.
	for (let iter = 0; iter < 2; iter++)
	{
		for (let i = 1; i < pts.length; i++)
		{
			const d = tmpB.subVectors(pts[i], pts[i - 1]);
			const len = d.length();
			if (len > 1e-6)
				pts[i].copy(pts[i - 1]).addScaledVector(d, chain.lengths[i] / len);
			collide(sim, pts[i]);
		}
	}
}

// Aim each bone at the next rope point, root first, so the skinned mesh follows the rope.
function aim(chain)
{
	for (let i = 0; i < chain.bones.length; i++)
	{
		const bone = chain.bones[i];
		bone.updateWorldMatrix(true, true);
		const from = bone.getWorldPosition(tmpA);
		const child = i + 1 < chain.bones.length
			? chain.bones[i + 1].getWorldPosition(tmpB)
			: tmpB.copy(chain.tipLocal).applyMatrix4(bone.matrixWorld);
		const current = child.sub(from).normalize();
		const wanted = new THREE.Vector3().subVectors(chain.points[i + 1], chain.points[i]).normalize();
		if (current.lengthSq() < 0.5 || wanted.lengthSq() < 0.5)
			continue;

		const swing = tmpQ.setFromUnitVectors(current, wanted);
		const world = bone.getWorldQuaternion(new THREE.Quaternion()).premultiply(swing);
		const parentWorld = bone.parent.getWorldQuaternion(tmpQ2);
		bone.quaternion.copy(parentWorld.invert().multiply(world));
	}

	chain.bones[0].updateWorldMatrix(false, true);
}

function step(sim, dt)
{
	for (const c of sim.colliders)
		c.bone.updateWorldMatrix(true, false);

	for (const chain of sim.chains)
	{
		restPose(chain);
		if (!sim.settled)
		{
			chain.points = chain.rest.map(p => p.clone());
			chain.previous = chain.rest.map(p => p.clone());
			chain.lengths = chain.rest.map((p, i) => i === 0
				? 0
				: p.distanceTo(chain.rest[i - 1]));
		}
	}

	// On the first frame let the hair fall into place before it is drawn; after that, fixed sub-steps of real time.
	let steps;
	if (!sim.settled)
	{
		steps = 240;
		sim.settled = true;
	}
	else
	{
		sim.accumulator = Math.min(sim.accumulator + dt, 0.1);
		steps = Math.floor(sim.accumulator / SubStep);
		sim.accumulator -= steps * SubStep;
	}

	for (const chain of sim.chains)
	{
		for (let s = 0; s < steps; s++)
			integrate(sim, chain, SubStep);
		aim(chain);
	}
}
