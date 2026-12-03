"""Read static COLLADA triangles with scene transforms; explicit units, no optical assumptions."""
import math
import xml.etree.ElementTree as ET

def metadata(path):
    root=ET.parse(path).getroot();ns={'c':root.tag.split('}')[0][1:]}
    unit=root.find('c:asset/c:unit',ns)
    scale=float(unit.get('meter','1')) if unit is not None else 1.0
    up=root.findtext('c:asset/c:up_axis',default='Y_UP',namespaces=ns)
    if scale not in (.001,1):raise ValueError('DAE 单位不是毫米或米，请先转换单位。')
    if up not in ('Z_UP','Y_UP','X_UP'):raise ValueError('DAE 上方向无效。')
    return root,ns,scale,up

def load_mesh(path,scale,o3d):
    import numpy as np
    root,ns,declared,up=metadata(path);geometries={}
    for geometry in root.findall('c:library_geometries/c:geometry',ns):
        mesh=geometry.find('c:mesh',ns)
        if mesh is None:continue
        sources={}
        for source in mesh.findall('c:source',ns):
            accessor=source.find('c:technique_common/c:accessor',ns);array=source.find('c:float_array',ns)
            if accessor is None or array is None:continue
            stride=int(accessor.get('stride','1'));offset=int(accessor.get('offset','0'));count=int(accessor.get('count','0'))
            values=np.fromstring(array.text or '',sep=' ')
            if stride<3 or offset<0 or count<1 or offset+count*stride>len(values):continue
            sources['#'+source.get('id')]=values[offset:offset+count*stride].reshape(count,stride)[:,:3]
        vertices={}
        for item in mesh.findall('c:vertices',ns):
            position=next((i for i in item if i.get('semantic')=='POSITION'),None)
            if position is not None:vertices['#'+item.get('id')]=sources[position.get('source')]
        pieces=[]
        for primitive in mesh:
            kind=primitive.tag.rsplit('}',1)[-1]
            if kind not in ('triangles','polylist','polygons'):continue
            inputs=primitive.findall('c:input',ns);width=max(int(i.get('offset','0')) for i in inputs)+1
            vertex=next(i for i in inputs if i.get('semantic')=='VERTEX');offset=int(vertex.get('offset','0'))
            points=vertices[vertex.get('source')]
            if kind=='polylist' and any(int(v)!=3 for v in primitive.findtext('c:vcount','',ns).split()):raise ValueError('DAE 包含非三角多边形，请在模型软件中三角化后导入。')
            faces=[]
            for indices in primitive.findall('c:p',ns):
                flat=np.fromstring(indices.text or '',sep=' ',dtype=np.int64)
                if len(flat)%(width*3) or kind=='polygons' and len(flat)!=width*3:raise ValueError('DAE 面索引无效或尚未三角化。')
                faces.extend(flat.reshape(-1,width)[:,offset].reshape(-1,3))
            faces=np.asarray(faces,dtype=np.int64).reshape(-1,3)
            if len(faces) and (faces.min()<0 or faces.max()>=len(points)):raise ValueError('DAE 面索引超出顶点范围。')
            pieces.append((points,faces))
        geometries['#'+geometry.get('id')]=pieces
    all_vertices=[];all_faces=[];total=0
    axis=np.eye(4)
    if up=='Y_UP':axis[:3,:3]=[[1,0,0],[0,0,-1],[0,1,0]]
    elif up=='X_UP':axis[:3,:3]=[[0,0,-1],[0,1,0],[1,0,0]]
    def visit(node,parent):
        nonlocal total
        local=np.eye(4)
        for item in node:
            kind=item.tag.rsplit('}',1)[-1]
            if kind not in ('matrix','translate','rotate','scale'):continue
            values=np.fromstring(item.text or '',sep=' ');t=np.eye(4)
            if kind=='matrix':t=values.reshape(4,4).T
            elif kind=='translate':t[:3,3]=values
            elif kind=='scale':t[:3,:3]=np.diag(values)
            else:
                vector=values[:3];norm=np.linalg.norm(vector)
                if norm<1e-15:raise ValueError('DAE 旋转轴无效。')
                vector=vector/norm;x,y,z=vector;a=math.radians(values[3]);cross=np.array([[0,-z,y],[z,0,-x],[-y,x,0]])
                t[:3,:3]=np.eye(3)*math.cos(a)+(1-math.cos(a))*np.outer(vector,vector)+math.sin(a)*cross
            local=local@t
        world=parent@local
        if not np.isfinite(world).all():raise ValueError('DAE 变换含无效数值。')
        if node.find('c:instance_controller',ns) is not None or node.find('c:instance_node',ns) is not None:raise ValueError('请将 DAE 骨骼或实例引用烘焙为静态模型。')
        for instance in node.findall('c:instance_geometry',ns):
            for vertices,faces in geometries[instance.get('url')]:
                points=(vertices@world[:3,:3].T+world[:3,3])*scale
                if not np.isfinite(points).all():raise ValueError('DAE 顶点含无效数值。')
                if np.linalg.det(world[:3,:3])<0:faces=faces[:,[0,2,1]]
                all_vertices.append(points);all_faces.append(faces+total);total+=len(points)
        for child in node.findall('c:node',ns):visit(child,world)
    active=root.find('c:scene/c:instance_visual_scene',ns)
    scene=next((s for s in root.findall('c:library_visual_scenes/c:visual_scene',ns) if active is not None and '#'+s.get('id','')==active.get('url')),None)
    if scene is None:raise ValueError('DAE 缺少有效场景。')
    for node in scene.findall('c:node',ns):visit(node,axis)
    if not all_vertices or not any(len(f) for f in all_faces):raise ValueError('DAE 没有可用三角面。')
    mesh=o3d.geometry.TriangleMesh(o3d.utility.Vector3dVector(np.concatenate(all_vertices)),o3d.utility.Vector3iVector(np.concatenate(all_faces)))
    mesh.compute_vertex_normals();return mesh
