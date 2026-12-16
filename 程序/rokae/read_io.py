"""Isolated xCore SDK reader. Read-only signals, six axes and optional RL feedback."""
import sys,json,math,time

def finite(values,n):
    return len(values)==n and all(type(x) in (int,float) and math.isfinite(x) for x in values)

class Feedback:
    def __init__(self):
        self.retry=0
    def read(self,robot,sdk):
        out={}
        try:
            ec={}
            q=list(robot.jointPos(ec))
            if ec.get('ec')==0 and finite(q,6) and all(abs(x)<=8*math.pi for x in q):
                out['axes_deg']=[math.degrees(x) for x in q]
        except Exception:
            pass  # Older SDKs may only support digital signals.
        if time.monotonic()<self.retry:return out
        try:
            ec={}
            result=sdk.PyTypeVectorFloat()
            robot.readRegister("GZCTrace",0,result,ec)
            if ec.get("ec")!=0:raise ValueError("GZCTrace unavailable")
            t=list(result.content())
            if not finite(t,16) or t[0]!=8401:return out
            if any(int(t[i])!=t[i] or not 0<=t[i]<=16777215 for i in (1,2,3,4,5,13,14,15)):return out
            if not 1<=t[1]<=999999 or not 1<=t[2]<=999999 or t[15] not in (1,2,3,4):return out
            if t[5] not in (0,1):return out
            if t[5] and (t[4]!=1100 or t[14]!=1 or abs(sum(x*x for x in t[9:13])-1)>.01):return out
            if not t[5]:t[6:13]=[0]*7
            out["rl_trace"]=t
        except Exception:
            self.retry=time.monotonic()+15
        return out

def sample(robot,board,start,count):
    result=[]
    for kind,get in [('DI',robot.getDI),('DO',robot.getDO)]:
        vals=[]
        for port in range(start,start+count):
            ec={}
            value=get(board,port,ec)
            if ec.get('ec')!=0 or type(value)!=bool:
                raise ValueError(f"珞石 B{board} {kind}{port} · {ec.get('message', '无效读数')} ({ec.get('ec')})")
            vals.append(value)
        result.append(vals)
    return result
def reply(**obj):
    print('GZC_FRAME '+json.dumps(obj),flush=True)
if __name__=='__main__':
    robot=None
    try:
        import xCoreSDK_python as sdk
        ip,model,b,s,n=sys.argv[1:]
        robot=(sdk.StandardRobot,sdk.xMateRobot,sdk.xMateErProRobot,sdk.xMateCr5Robot,sdk.PCB3Robot,sdk.PCB4Robot)[int(model)](ip)
        feedback=Feedback()
        for line in sys.stdin:
            if line.strip()!='read':break
            reply(bits=sample(robot,int(b),int(s),int(n)),**feedback.read(robot,sdk))
    except Exception as exc:
        reply(error=str(exc))
    finally:
        if robot is not None:robot.disconnectFromRobot({})
