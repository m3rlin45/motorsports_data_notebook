
import pickle, sys, numpy as np, pandas as pd
sys.path.insert(0, 'data')
import merit
w = merit.windows()
print(type(w), getattr(w, 'shape', None)); print(list(w.columns) if hasattr(w,'columns') else list(w.keys())[:30])
for f in ['chair_target_dc.pkl','chair_sideslip.pkl']:
    o = pickle.load(open(f,'rb'))
    print(f, type(o), getattr(o,'shape',None))
    print(list(o.columns) if hasattr(o,'columns') else (list(o.keys())[:30] if isinstance(o,dict) else o))
