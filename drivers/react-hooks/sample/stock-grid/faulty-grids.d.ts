declare module 'virtual:faulty-grids' {
  const grids: Array<{ name: string; what: string; layout: boolean; StockGrid: import('react').ComponentType<import('./StockGrid.tsx').StockGridProps> }>;
  export default grids;
}
