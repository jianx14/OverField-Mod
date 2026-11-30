"""Frozen layout: 1 Blender unit = 1 metre; all design dimensions below in mm.
Blender x east, y north, z up; Unity anchors supplied separately as x/up/north.
Buildings are exteriors. Pavements, roads and plaza are continuous walkable surfaces.
"""
LAND_MM = (140000, 120000)
LAND_CENTER_MM = (0, 5000, -500)
ROAD_WIDTH_MM = 8000
BUILDINGS = [
 # name,x,y,width,depth,height,facade,roof,front_rotation_degrees
 ('Cafe',-24000,-10000,14000,12000,9000,'cream','terracotta',0),
 ('Grocery',-7000,-10000,13000,12000,7500,'sage','slate',0),
 ('Fashion',10000,-10000,14000,12000,11000,'peach','terracotta',0),
 ('Jewelry',27000,-10000,12000,12000,8500,'blue','slate',0),
 ('Bookshop',-51000,-10000,15000,13000,10000,'peach','slate',0),
 ('Bakery',51000,-10000,15000,13000,8000,'cream','terracotta',0),
 ('WestHotel',-51000,25000,16000,18000,18000,'blue','slate',0),
 ('Townhall',0,30000,24000,14000,12000,'cream','terracotta',0),
 ('Library',-25000,28000,14000,16000,11000,'sage','slate',0),
 ('HarborOffice',-51000,-40000,15000,12000,9000,'blue','terracotta',0),
 ('FishMarket',-24000,-40000,18000,12000,6500,'cream','slate',0),
 ('SeasideInn',25000,-40000,16000,12000,12000,'peach','terracotta',0),
 ('BoatHouse',51000,-40000,17000,12000,6500,'sage','slate',0),
 ('Home01',-54000,53000,11000,10000,9000,'cream','terracotta',0),
 ('Home02',-44500,54000,7000,10000,11000,'peach','slate',0),
 ('Home03',-22000,54000,11000,10000,8500,'blue','terracotta',0),
 ('Home04',-11000,54000,10000,10000,10000,'sage','terracotta',0),
 ('Home05',11000,54000,11000,10000,9000,'cream','slate',0),
 ('Home06',53000,53000,12000,10000,11000,'peach','terracotta',0),
 ('EastApartments',54000,26000,15000,16000,16000,'cream','slate',0),
]
ANCHORS = [
 ('PlayerSpawn',(0,0.15,-21),None),
 ('Cafe_Aya',(-26,0.15,-18),'10001'),
 ('Cafe_Azusa',(-20,0.15,-18),'10002'),
 ('Grocery_Shelly',(-7,0.15,-18),'10003'),
 ('Clothing_Richard',(10,0.15,-18),'10004'),
 ('Jewelry_Yuyue',(27,0.15,-18),'10007'),
 ('Seaside_Changtaishi',(-9,0.15,-50),'10008'),
]
# Collision is intentional on architecture/ground/benches/trunks/railings; facade ornaments have none.
# Joined by collision category + material + 35 m spatial tile, <=150 renderer target, <200k triangles.
