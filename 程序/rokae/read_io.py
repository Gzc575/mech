"""Isolated xCore SDK reader. Only read digital signals."""
import sys,json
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
        for line in sys.stdin:
            if line.strip()!='read':break
            reply(bits=sample(robot,int(b),int(s),int(n)))
    except Exception as exc:
        reply(error=str(exc))
    finally:
        if robot is not None:robot.disconnectFromRobot({})
