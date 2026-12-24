"""Run with the GZC geometry Python interpreter."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'StlFaces'))
try:
    import worker as tool
except ModuleNotFoundError as exc:
    if exc.name in ('scene_locator','numpy','open3d'):
        raise unittest.SkipTest('GZC geometry runtime required')
    raise


class PerFaceDepth(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        tool.here = Path(tmp.name)
        self.src = tool.here / 'input.stl'

    def box(self, scale):
        tool.scale = scale
        mesh = tool.o3d.geometry.TriangleMesh.create_box(80/scale,60/scale,10/scale)
        mesh.compute_triangle_normals()
        self.assertTrue(tool.o3d.io.write_triangle_mesh(str(self.src),mesh))
        tool.load(self.src)
        x = tool.pick([100/scale,20/scale,5/scale],[-1,0,0])
        z = tool.pick([20/scale,20/scale,100/scale],[0,0,-1])
        self.assertEqual(z,tool.pick([60/scale,40/scale,100/scale],[0,0,-1]))
        self.assertEqual(len(tool.cache),2)
        return dict(op='preview',ids=[x,z],amount=[5,2],scale=scale,reverse=False)

    def test_apply_and_backup(self):
        request=self.box(1000)
        old=self.src.read_bytes()
        tool.dispatch(request)
        output=(tool.here/'copy.stl').read_bytes()
        self.assertEqual(old,self.src.read_bytes())
        apply=dict(op='apply',scale=1000,path=str(self.src))
        result=tool.dispatch(apply)
        self.assertEqual(old,Path(result['backup']).read_bytes())
        self.assertNotEqual(old,output)
        self.assertEqual(output,self.src.read_bytes())
        with self.assertRaises(ValueError):
            tool.dispatch(apply)

    def test_external_change_blocks_apply(self):
        tool.dispatch(self.box(1))
        self.src.write_bytes(b'changed')
        with self.assertRaises(ValueError):
            tool.dispatch(dict(op='apply',scale=1,path=str(self.src)))
        self.assertEqual(self.src.read_bytes(),b'changed')

    def test_distinct_depths_on_adjacent_faces(self):
        for scale in [1,1000]:
            request = self.box(scale)
            tool.dispatch(request)
            out = tool.o3d.io.read_triangle_mesh(str(tool.here/'copy.stl'))
            out.remove_duplicated_vertices()
            self.assertTrue(out.is_watertight())
            tool.np.testing.assert_allclose(out.get_max_bound()*scale,[85,60,12],atol=.00001)
            tool.np.testing.assert_allclose(out.get_min_bound(),[0,0,0])

    def test_no_invalid_or_stale_export(self):
        request = self.box(1)
        with self.assertRaises(ValueError):
            tool.dispatch(dict(request,amount=[2,0]))
        self.src.write_bytes(b'changed')
        with self.assertRaises(ValueError):
            tool.dispatch(request)
        self.assertFalse((tool.here/'copy.stl').exists())

    def test_tiny_triangles_share_connected_plane_without_nearby_layer(self):
        tool.scale = 1
        vertices = [
            [0,0,0], [.001,0,0], [0,.001,0], [.001,.001,.000002],
            [0,0,.00008], [.001,0,.00008], [0,.001,.00008],
        ]
        mesh = tool.mesh_of(vertices, [[0,1,2],[1,3,2],[4,5,6]])
        mesh.compute_triangle_normals()
        self.assertTrue(tool.o3d.io.write_triangle_mesh(str(self.src),mesh))
        tool.load(self.src)
        key = tool.pick([.0002,.0002,-.01],[0,0,1])
        self.assertEqual(len(tool.cache[key]),2)

    def test_one_pick_selects_dense_tessellated_sheet(self):
        tool.scale = 1000
        n = 60
        vertices = [[x*.001,y*.001,0] for y in range(n+1) for x in range(n+1)]
        faces = []
        for y in range(n):
            for x in range(n):
                a = y*(n+1)+x
                faces.extend([[a,a+1,a+n+1],[a+1,a+n+2,a+n+1]])
        mesh = tool.mesh_of(vertices, faces)
        mesh.compute_triangle_normals()
        self.assertTrue(tool.o3d.io.write_triangle_mesh(str(self.src),mesh))
        tool.load(self.src)
        picked = tool.dispatch(dict(op='pick',scale=1000,origin=[.0205,.0205,.1],direction=[0,0,-1],known=[]))
        self.assertEqual(picked['triangles'], 2*n*n)


if __name__ == '__main__':
    unittest.main()
