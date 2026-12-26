import numpy as np
y,x=np.mgrid[-160:161,-160:161]
r=np.hypot(x,y)
for path in ['motion.bin','kawase/motion.bin']:
 a=np.fromfile(path,dtype='<f2').reshape(65,321,321).astype('f')*255
 print(path)
 for R in [60,80,100,120,145]:
  vals=a[:,abs(r-R)<.45]
  print(R,'mean, angular stddev, temporal stddev, frame delta RMS',*[round(float(v),3) for v in [vals.mean(),vals.std(axis=1).mean(),vals.std(axis=0).mean(),np.sqrt((np.diff(vals,axis=0)**2).mean())]])
