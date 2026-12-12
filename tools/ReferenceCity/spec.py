"""Reference-driven city. All design values mm. 1 BU=1m; X right,Y background,Z up.
Front facades face -Y; reference camera (35,-58,41) looks toward (0,8,5).
Single perspective image: metric dimensions inferred, not measured.
"""
OUT=r'C:\Users\86156\Desktop\工具\mod\artifacts\reference-city'
CAMERA_MM=(35000,-58000,41000)
TARGET_MM=(1000,8000,4500)
BUILDINGS=[('Cafe',-16000,8500,10500,13000,10500),('Bloom',-6500,8500,8000,13000,12000),('BlueShop',500,8000,6000,12000,9800)]
ROAD_X_MM=11500
ROAD_WIDTH_MM=6500
PLAZA_MM=(-5000,-7000,25000,16000)
SAKURA_MM=[(22500,11000,9500),(31000,13000,11000),(35000,24000,10500),(22000,27000,10000),(31000,35000,10000),(40000,18000,11000)]
GREEN_MM=[(-16000,-14000,8500),(11500,-18000,7000),(5500,-3000,6500),(5000,27000,10000),(-1000,27000,10500),(-6000,32000,9000)]
