"""Local protocol and graph checks. No robot, PLC or camera required."""
import socket
import unittest
from types import SimpleNamespace
from test_viz_flow import node
from rl_session import Vision
from vision_sim_points import read_branch, viz_layout, collect_flow


class Paths(unittest.TestCase):
    def test_plc(self):
        s=SimpleNamespace(signal='io',scheme='pair')
        for s.route,expected in [(0,None),(1,0),(1,None),(2,None),(0,None),(2,1)]:
            self.assertEqual(read_branch(s),expected)
        s.route=3
        with self.assertRaises(ValueError):
            read_branch(s)
        s.scheme='trigger'
        for s.route,expected in [(2,None),(3,1),(1,None),(0,None),(1,0)]:
            self.assertEqual(read_branch(s),expected)

    def test_selected(self):
        nodes=[node(1,'move',137),node(137,'branch_by_msg',7,8)]
        nodes.extend(dict(node(i,'visual_move',137),send=True) for i in (7,8))
        g=dict(entry=1,points=nodes)
        self.assertEqual([p['sent'] for p in viz_layout(g,'partial')['plans']],[[7],[8]])
        with self.assertRaisesRegex(ValueError,'未勾选'):
            viz_layout(g,'full')
        nodes[0]['send']=True
        self.assertEqual(viz_layout(g,'full')['prefix'],1)

    def test_socket(self):
        for port in (0,1):
            s=object.__new__(Vision)
            s.timeout=2
            s.axes=[0]*6
            with socket.socket() as server:
                server.bind(('127.0.0.1',0))
                server.listen()
                with socket.create_connection(server.getsockname()) as s.sock,server.accept()[0] as peer:
                    peer.settimeout(2)
                    with s.sock.makefile('rb') as s.stream:
                        peer.sendall(b'201,2103\r203,2105\r205,2100,0,1,2,100,0,0,0,0,0,0,0\r'
                                     b'205,2100,1,1,1,200,0,0,0,0,0,0,0\r')
                        s.start_viz()
                        p=dict(sent=[4,5],pick=2)
                        targets=s.plan(dict(branch=137,plans=[p,p]),port,True)
                        self.assertEqual(list(targets),[4,5])
                        data=b''
                        while data.count(b'\r')<4:
                            chunk=peer.recv(256)
                            self.assertTrue(chunk)
                            data+=chunk
                        self.assertTrue(data.startswith(b'201,2,'))
                        self.assertTrue(data.endswith(f'203,137,{port+1}\r205,2\r205,2\r'.encode()))

    def test_bad_packet(self):
        s=object.__new__(Vision)
        for payload in ([1,1,2]+[0]*8,[1,2,1]+[0]*8,[0,0,0]):
            s.exchange=lambda *args:[205,2100]+payload
            with self.assertRaises(ValueError):
                s.plan(dict(branch=None,plans=[dict(sent=[7],pick=1)]),0,True)

    def test_exhaustion(self):
        nodes=[node(1,'visual_look',2,service='A'),node(2,'visual_move',3,service='A'),
               dict(node(3,'vision_result_used_up',4,5,service='A'),selected=2),
               node(4,'stop_execution'),node(5,'stop_execution')]
        for count,port in [(1,1),(2,0)]:
            jobs=[dict(name='A',poses=[[1]]*count)]
            rows=collect_flow(dict(entry=1,points=nodes),jobs,'strict')['flow']
            self.assertEqual(rows[2]['port'],port)
