"""Extrude selected STL face regions in the source CAD frame."""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from scene_locator import o3d
import numpy as np


def mesh_of(vertices, faces):
    mesh = o3d.geometry.TriangleMesh(
        o3d.utility.Vector3dVector(np.asarray(vertices, dtype=float)),
        o3d.utility.Vector3iVector(np.asarray(faces, dtype=np.int32)))
    mesh.remove_unreferenced_vertices()
    return mesh


def directed_edges(faces):
    return np.column_stack((faces[:, [0, 1, 2]].ravel(), faces[:, [1, 2, 0]].ravel()))


def boundary(faces):
    edges = directed_edges(faces)
    canonical = np.sort(edges, axis=1)
    _, first, inverse, counts = np.unique(canonical, axis=0, return_index=True,
                                          return_inverse=True, return_counts=True)
    balance = np.bincount(inverse, np.where(edges[:, 0] < edges[:, 1], 1, -1))
    if (counts > 2).any() or (balance[counts == 2] != 0).any():
        raise ValueError('所选零件包含非流形边或面朝向不一致，请在源 STL 修复网格后重试。')
    return edges[first[counts == 1]]


def signed_volume(vertices, faces):
    tri = vertices[faces]
    tri = tri - tri[0, 0]
    return np.einsum('ij,ij->i', tri[:, 0], np.cross(tri[:, 1], tri[:, 2])).sum() / 6


def is_cavity(vertices, faces, labels, component, local):
    """A negative shell inside another closed shell bounds a void, not a solid."""
    points = vertices[np.unique(local)]
    minimum, maximum = points.min(axis=0), points.max(axis=0)
    for other in np.unique(labels):
        if other == component:
            continue
        shell = faces[labels == other]
        other_points = vertices[np.unique(shell)]
        if not ((other_points.min(axis=0) < minimum).all() and
                (other_points.max(axis=0) > maximum).all()):
            continue
        outer = mesh_of(vertices, shell)
        if not outer.is_edge_manifold(False) or signed_volume(vertices, shell) <= 0:
            continue
        scene = o3d.t.geometry.RaycastingScene()
        scene.add_triangles(o3d.t.geometry.TriangleMesh.from_legacy(outer))
        samples = points[np.linspace(0, len(points)-1, min(len(points), 32), dtype=int)]
        inside = scene.compute_occupancy(o3d.core.Tensor(samples, dtype=o3d.core.Dtype.Float32),
                                         nsamples=3).numpy()
        if (inside > .5).all():
            return True
    return False

def island_regions(faces, groups, vertices, thickness):
    """Move shared vertices to the intersection of the adjoining offset planes."""
    coordinates = vertices[faces]
    normals = np.cross(coordinates[:, 1] - coordinates[:, 0],
                       coordinates[:, 2] - coordinates[:, 0])
    per_face = np.zeros_like(normals)
    normals_by_vertex = {}
    distances = {}
    for group in np.unique(groups):
        mask = groups == group
        direction = normals[mask].sum(axis=0)
        length = np.linalg.norm(direction)
        if length <= 1e-20:
            raise ValueError('所选区域未形成一致的平面，请重新选面。')
        direction /= length
        plane_points = vertices[np.unique(faces[mask])]
        if np.ptp((plane_points - plane_points[0]) @ direction) > .000051:
            raise ValueError('所选区域超出平面容差，请分别选择各个面。')
        per_face[mask] = direction
        for vertex in np.unique(faces[mask]):
            normals_by_vertex.setdefault(int(vertex), []).append(direction)
            distances.setdefault(int(vertex), []).append(thickness[group])

    selected = np.unique(faces)
    delta = np.empty((len(selected), 3))
    for i, vertex in enumerate(selected):
        planes = np.asarray(normals_by_vertex[int(vertex)])
        target = np.asarray(distances[int(vertex)])
        if len(planes) == 1:
            delta[i] = target[0] * planes[0]
            continue
        offset = np.linalg.lstsq(planes, target, rcond=1e-7)[0]
        if (np.linalg.norm(offset) > target.max() * 8 or
                np.any(np.abs(planes @ offset - target) > target * .001)):
            raise ValueError('相邻面的偏移在转角处无法闭合，请减少选面或分次加厚。')
        delta[i] = offset
    shifted = vertices[selected] + delta
    offset_triangles = shifted[np.searchsorted(selected, faces)]
    rounded_normals = np.cross(offset_triangles[:, 1] - offset_triangles[:, 0],
                               offset_triangles[:, 2] - offset_triangles[:, 0])
    if (np.einsum('ij,ij->i', per_face, rounded_normals) <= 1e-20).any():
        raise ValueError('加厚后有三角面翻转或塌陷，请减小厚度。')
    return selected, shifted


def check_solid(vertices, faces):
    mesh = mesh_of(vertices, faces)
    if not mesh.is_edge_manifold(False) or not mesh.is_vertex_manifold():
        raise ValueError('加厚后出现开边或非流形顶点，请调整选面或厚度。')
    if mesh.is_self_intersecting():
        raise ValueError('加厚面与模型相交，请减小厚度或调整选面。')
    return mesh


def thicken(vertices, faces, regions, thickness, reverse_open=False):
    thickness = np.broadcast_to(np.asarray(thickness, dtype=float), (len(regions),))
    if not np.isfinite(thickness).all() or (thickness <= 0).any():
        raise ValueError('厚度必须为大于 0 的毫米数。')
    groups = np.full(len(faces), -1, dtype=np.int32)
    for group, region in enumerate(regions):
        if (not region or any(type(index) is not int or index < 0 or index >= len(faces)
                              for index in region)):
            raise ValueError('选面索引无效，请重新加载 STL。')
        if (groups[region] >= 0).any():
            raise ValueError('选面区域重叠，请清除选面后重新选择。')
        groups[region] = group
    if not (groups >= 0).any():
        raise ValueError('请先选择至少一个面。')

    mesh = mesh_of(vertices, faces)
    labels, _, _ = mesh.cluster_connected_triangles()
    labels = np.asarray(labels)
    selected_components = np.unique(labels[groups >= 0])
    all_vertices = [vertices]
    keep = [faces[~np.isin(labels, selected_components)]]
    additions = []
    vertex_count = len(vertices)
    open_surfaces_remain = False

    for component in selected_components:
        ids = np.flatnonzero(labels == component)
        local = faces[ids].copy()
        is_closed = len(boundary(local)) == 0
        selection = groups[ids] >= 0
        # A consistently inverted closed shell is a common STL import issue.
        # Orient the touched shell geometrically before choosing the outward direction.
        invert = reverse_open
        if is_closed:
            negative = signed_volume(vertices, local) < 0
            if negative and is_cavity(vertices, faces, labels, component, local):
                raise ValueError("所选面属于封闭内腔，直接加厚会与内壁重叠。请选择外部表面。")
            invert = negative
        if invert:
            local = local[:, [0, 2, 1]]
        original_patch = local[selection]
        rims = boundary(original_patch)
        source_ids, moved = island_regions(original_patch, groups[ids][selection],
                                            vertices, thickness)
        offsets = np.searchsorted(source_ids, original_patch) + vertex_count
        rim_offsets = np.searchsorted(source_ids, rims) + vertex_count
        sides = np.concatenate((
            np.column_stack((rims[:, 0], rims[:, 1], rim_offsets[:, 1])),
            np.column_stack((rims[:, 0], rim_offsets[:, 1], rim_offsets[:, 0]))))
        added = np.concatenate((offsets, sides))
        all_vertices.append(moved)
        updated_vertices = np.concatenate(all_vertices)
        vertex_count += len(moved)

        if is_closed:
            remaining = local[~selection]
            merged = np.concatenate((remaining, added))
            check_solid(updated_vertices, merged)
            before, after = signed_volume(vertices, local), signed_volume(updated_vertices, merged)
            if not (before > 0 and after > before):
                raise ValueError('所选区域未产生向外增加的体积，请调整选面或厚度。')
            keep.append(remaining)
        else:
            # An open sheet has no inside. Keep its untouched faces, and close
            # just the selected slab using the original patch as its base.
            base = original_patch[:, [0, 2, 1]]
            check_solid(updated_vertices, np.concatenate((added, base)))
            keep.append(np.concatenate((faces[ids][~selection], base)))
            open_surfaces_remain |= (~selection).any()
        additions.append(added)
    return np.concatenate(all_vertices), np.concatenate(keep), np.concatenate(additions), bool(open_surfaces_remain)
